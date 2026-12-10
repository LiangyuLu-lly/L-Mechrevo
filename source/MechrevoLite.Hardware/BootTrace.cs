using System.Diagnostics;

namespace MechrevoLite.Hardware
{
    /// <summary>
    /// 启动阶段打点：记录每个里程碑距上一步的耗时。
    /// 只在怀疑启动卡顿时才有意义，所以按错误级写，保证低日志级别下也能落盘。
    /// </summary>
    public static class BootTrace
    {
        private static readonly Stopwatch Watch = Stopwatch.StartNew();
        private static readonly object Gate = new();
        private static long _last;

        public static void Mark(string tag)
        {
            long now = Watch.ElapsedMilliseconds;
            lock (Gate)
            {
                long delta = now - _last;
                _last = now;
                Logger.WriteError("[boot-trace] " + tag + " · +" + delta + "ms（累计 " + now + "ms）");
            }
        }
    }
}
