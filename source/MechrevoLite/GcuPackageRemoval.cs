using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MechrevoLite.Properties;

namespace MechrevoLite;

/// <summary>
/// 在应用内移除本程序安装的 GCU：停掉并删除本程序 GCU 目录下的 GCUBridge / GCUService 服务，删掉 {app}\GCU 下的 GCU 本体目录。
/// <para>⛔ 只处理可执行文件位于本程序 GCU 目录内的服务与进程：其它位置的同名服务（官方控制台 / 外置 GCU 包）一律不碰。</para>
/// <para>⛔ 不碰官方控制台、不删 UWACPIDriver 驱动库条目、不删 HKLM\SOFTWARE\OEM 下的厂商键（自定义风扇曲线 / 灯效在里面）。</para>
/// </summary>
internal static class GcuPackageRemoval
{
	private const string ServiceName = "GCUBridge";

	// GCU 包里还有一个 GCUService；只删 GCUBridge 会留下一个指向已删目录的自启动服务。
	private const string ServiceName2 = "GCUService";

	/// <summary>确认后移除；返回是否成功与逐条结果（供界面显示）。</summary>
	internal static async Task<(bool Ok, string Detail)> RemoveAsync(IWin32Window owner)
	{
		string root = GcuRoot();
		DialogResult answer = MessageBox.Show(owner,
			string.Format(Strings.GcuRemoveConfirmFormat,
				Path.Combine(root, "AiStoneService"),
				Path.Combine(root, "UniwillService")),
			Strings.GcuRemoveTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
		if (answer != DialogResult.Yes)
		{
			return (false, Strings.GcuRemoveCancelled);
		}
		(bool Ok, string Detail) result = await Task.Run(RemoveCore);
		Logger.WriteError("[gcu-remove] " + result.Detail.Replace(Environment.NewLine, " | "));
		if (result.Ok)
		{
			MessageBox.Show(owner, Strings.GcuRemoveSuccess + Environment.NewLine + Environment.NewLine + result.Detail,
				Strings.GcuRemoveTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
		}
		else
		{
			MessageBox.Show(owner, Strings.GcuRemovePartial + Environment.NewLine + Environment.NewLine + result.Detail
				+ Environment.NewLine + Environment.NewLine + Strings.GcuRemovePartialHint,
				Strings.GcuRemoveTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
		}
		return result;
	}

	/// <summary>服务探针结果：不存在 / 属于本程序 / 属于别处 / 查不出来。</summary>
	private enum ServiceProbe
	{
		Absent,
		Ours,
		Foreign,
		Unknown
	}

	private static (bool Ok, string Detail) RemoveCore()
	{
		StringBuilder log = new();
		bool ok = true;
		string root = GcuRoot();
		string[] names = new[] { ServiceName, ServiceName2 };
		// 先按可执行文件位置判定归属：只有指向本程序 GCU 目录的服务才算本程序的，
		// 其它位置（官方控制台 / 外置 GCU 包）的同名服务一律不碰。
		List<string> ours = new();
		foreach (string name in names)
		{
			ServiceProbe probe = ProbeService(name, root, out string imagePath);
			switch (probe)
			{
			case ServiceProbe.Ours:
				ours.Add(name);
				log.AppendLine(string.Format(Strings.GcuRemoveServiceOurs, name, imagePath));
				break;
			case ServiceProbe.Foreign:
				log.AppendLine(string.Format(Strings.GcuRemoveServiceForeign, name, imagePath));
				break;
			case ServiceProbe.Unknown:
				ok = false;
				log.AppendLine(string.Format(Strings.GcuRemoveServiceUnknown, name));
				break;
			}
		}
		foreach (string name in ours)
		{
			if (!RunSc("stop " + name, log))
			{
				log.AppendLine(string.Format(Strings.GcuRemoveStopUnconfirmed, name));
			}
		}
		WaitStopped(20000, root, log);
		KillProcesses(root, log);
		foreach (string name in ours)
		{
			if (ProbeService(name, root, out _) != ServiceProbe.Ours)
			{
				continue;
			}
			if (!RunSc("delete " + name, log))
			{
				ok = false;
				log.AppendLine(string.Format(Strings.GcuRemoveDeleteFailed, name));
			}
			else if (ProbeService(name, root, out _) == ServiceProbe.Ours)
			{
				ok = false;
				log.AppendLine(string.Format(Strings.GcuRemoveStillExists, name));
			}
		}
		foreach (string dir in new[] { Path.Combine(root, "AiStoneService"), Path.Combine(root, "UniwillService") })
		{
			if (!Directory.Exists(dir))
			{
				continue;
			}
			try
			{
				Directory.Delete(dir, recursive: true);
				log.AppendLine(string.Format(Strings.GcuRemoveDirDeleted, dir));
			}
			catch (Exception ex)
			{
				ok = false;
				log.AppendLine(string.Format(Strings.GcuRemoveDirDeleteFailed, dir, ex.Message));
			}
		}
		return (ok, log.ToString().TrimEnd());
	}

	private static string GcuRoot()
	{
		return Path.Combine(AppContext.BaseDirectory, "GCU");
	}

	private static ServiceProbe ProbeService(string name, string root, out string imagePath)
	{
		imagePath = "";
		try
		{
			using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
				"SYSTEM\\CurrentControlSet\\Services\\" + name);
			if (key == null)
			{
				return ServiceProbe.Absent;
			}
			imagePath = key.GetValue("ImagePath") as string ?? "";
			if (imagePath.Length == 0)
			{
				// 读不到可执行路径就不敢删：宁可报失败，也不误删别人的服务。
				return ServiceProbe.Unknown;
			}
			return IsUnderRoot(imagePath, root) ? ServiceProbe.Ours : ServiceProbe.Foreign;
		}
		catch (Exception)
		{
			return ServiceProbe.Unknown;
		}
	}

	/// <summary>把服务 ImagePath 规整成绝对路径，判断是否落在本程序 GCU 目录内。</summary>
	private static bool IsUnderRoot(string imagePath, string root)
	{
		string path = imagePath.Trim();
		if (path.StartsWith("\"", StringComparison.Ordinal))
		{
			int end = path.IndexOf('"', 1);
			if (end > 1)
			{
				path = path.Substring(1, end - 1);
			}
		}
		else
		{
			// 未加引号时 ImagePath 可能带启动参数：截到第一个 .exe 为止。
			int exe = path.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
			if (exe > 0)
			{
				path = path.Substring(0, exe + 4);
			}
		}
		if (path.StartsWith("\\??\\", StringComparison.Ordinal))
		{
			path = path.Substring(4);
		}
		else if (path.StartsWith("\\SystemRoot\\", StringComparison.OrdinalIgnoreCase))
		{
			path = Path.Combine(Environment.SystemDirectory, path.Substring("\\SystemRoot\\".Length));
		}
		else if (path.StartsWith("System32\\", StringComparison.OrdinalIgnoreCase))
		{
			path = Path.Combine(Environment.SystemDirectory, path.Substring("System32\\".Length));
		}
		try
		{
			path = Environment.ExpandEnvironmentVariables(path);
			string full = Path.GetFullPath(path);
			string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)
				+ Path.DirectorySeparatorChar;
			return full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase);
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static void WaitStopped(int timeoutMs, string root, StringBuilder log)
	{
		long deadline = Environment.TickCount64 + timeoutMs;
		while (Environment.TickCount64 < deadline)
		{
			if (!HasOursProcessRunning(root))
			{
				log.AppendLine(Strings.GcuRemoveProcessesExited);
				return;
			}
			Thread.Sleep(300);
		}
		log.AppendLine(string.Format(Strings.GcuRemoveProcessesTimeout, timeoutMs / 1000));
	}

	private static bool HasOursProcessRunning(string root)
	{
		foreach (string name in new[] { "GCUService", "GCUBridge" })
		{
			foreach (Process process in Process.GetProcessesByName(name))
			{
				using (process)
				{
				if (IsOurProcess(process, root))
				{
					return true;
				}
				}
			}
		}
		return false;
	}

	private static bool IsOurProcess(Process process, string root)
	{
		try
		{
			string? path = process.MainModule?.FileName;
			if (string.IsNullOrEmpty(path))
			{
				return false;
			}
			string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)
				+ Path.DirectorySeparatorChar;
			return Path.GetFullPath(path).StartsWith(rootFull, StringComparison.OrdinalIgnoreCase);
		}
		catch (Exception)
		{
			// 读不到别人进程的路径（权限 / 位数不同）⇒ 当作不是本程序的，不结束它。
			return false;
		}
	}

	private static void KillProcesses(string root, StringBuilder log)
	{
		foreach (string name in new[] { "GCUService", "GCUBridge" })
		{
			try
			{
				foreach (Process process in Process.GetProcessesByName(name))
				{
					using (process)
					{
					if (!IsOurProcess(process, root))
					{
						log.AppendLine(string.Format(Strings.GcuRemoveProcessForeign, name, process.Id));
						continue;
					}
					process.Kill();
					if (process.WaitForExit(5000))
					{
						log.AppendLine(string.Format(Strings.GcuRemoveProcessKilled, name, process.Id));
					}
					else
					{
						log.AppendLine(string.Format(Strings.GcuRemoveProcessExitTimeout, name, process.Id));
					}
					}
				}
			}
			catch (Exception ex)
			{
				log.AppendLine(string.Format(Strings.GcuRemoveProcessKillFailed, name, ex.Message));
			}
		}
	}

	private static bool RunSc(string arguments, StringBuilder log)
	{
		try
		{
			ProcessStartInfo info = new("sc.exe", arguments)
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			};
			using Process process = Process.Start(info);
			if (process == null)
			{
				log.AppendLine(string.Format(Strings.GcuRemoveScStartFailed, arguments));
				return false;
			}
			string output = process.StandardOutput.ReadToEnd();
			string error = process.StandardError.ReadToEnd();
			if (!process.WaitForExit(15000))
			{
				log.AppendLine(string.Format(Strings.GcuRemoveScTimeout, arguments));
				return false;
			}
			log.AppendLine("sc " + arguments + " → exit=" + process.ExitCode);
			if (process.ExitCode != 0)
			{
				string extra = (output + error).Trim();
				if (extra.Length > 0)
				{
					log.AppendLine("  " + extra.Replace(Environment.NewLine, " "));
				}
			}
			return process.ExitCode == 0;
		}
		catch (Exception ex)
		{
			log.AppendLine(string.Format(Strings.GcuRemoveScException, arguments, ex.Message));
			return false;
		}
	}
}
