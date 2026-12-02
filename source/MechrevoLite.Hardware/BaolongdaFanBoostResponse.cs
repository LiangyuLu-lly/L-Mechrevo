using System;

namespace MechrevoLite.Hardware;

internal sealed class BaolongdaFanBoostResponse(int targetRpm, int baselineFirst, int baselineSecond, bool takeoverVerified)
{
	private int _consecutive;

	internal bool Observe(bool readOk, int firstRpm, int secondRpm)
	{
		bool matched = readOk && Matches(firstRpm, baselineFirst) && Matches(secondRpm, baselineSecond);
		_consecutive = matched ? _consecutive + 1 : 0;
		return _consecutive >= 2;
	}

	/// <summary>只要看到转速相对基线有响应就算接管成功；目标值仅作理想值参考。</summary>
	private const int MinResponseRpm = 120;

	private bool Matches(int rpm, int baseline)
	{
		if (rpm <= 0)
		{
			return false;
		}
		if (takeoverVerified && rpm >= targetRpm * 9 / 10)
		{
			return true;
		}
		if (baseline <= 0)
		{
			return rpm >= MinResponseRpm * 10;
		}
		// 宝龙达升速本来就慢，看到 5%（至少 120 RPM）的抬升就算已经接管生效。
		return rpm - baseline >= Math.Max(MinResponseRpm, baseline / 20);
	}
}
