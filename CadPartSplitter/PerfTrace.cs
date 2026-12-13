using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CadPartSplitter
{
    /// <summary>
    /// 分阶段耗时统计（线程安全）：回答「时间到底花在哪一步」。
    ///
    /// <para>
    /// 为什么要有它：整套流水线是「渲染 + 二值化 + 形态学 + 轮廓 + 逐列统计 + PDF 解析 + 文字/圈号/表格 + 逐张 PNG」
    /// 串起来的，只看总耗时无法判断该优化哪一段。这里把每一段都打上时间戳，
    /// 结束时输出一行 <c>[PERF]</c> 日志（并可选写 <c>perf.txt</c> / <c>perf_batch.csv</c>），
    /// 于是「优化前 42.0 秒 / 优化后 0.7 秒」这种对比有据可查，而不是凭感觉。
    /// </para>
    ///
    /// <para>
    /// 同一页内可以并行打点（<see cref="Add"/> 内部用 <see cref="ConcurrentDictionary{TKey,TValue}"/> 累加）。
    /// 用法：
    /// <code>
    /// PerfTrace perf = PerfTrace.Start(opts);
    /// using (perf.Step("渲染")) { ... }
    /// perf.Report("H310A20009", false);
    /// </code>
    /// 关闭时（<see cref="DetectorOptions.ProfilePerformance"/> = false）所有方法空转，
    /// <see cref="Step"/> 只返回一个共享空对象，不分配 <see cref="Stopwatch"/>。
    /// </para>
    /// </summary>
    public sealed class PerfTrace
    {
        /// <summary>一个阶段的累计值：总耗时、调用次数、单次最长。</summary>
        private sealed class Bucket
        {
            public long TotalMs;
            public long MaxMs;
            public int  Calls;
        }

        /// <summary>阶段名 → 累计值（并行时多线程累加同一个阶段）。</summary>
        private readonly ConcurrentDictionary<string, Bucket> _buckets =
            new ConcurrentDictionary<string, Bucket>(StringComparer.Ordinal);

        /// <summary>阶段出现顺序（按第一次打点的时间排序，输出比字典顺序好读）。</summary>
        private readonly List<string> _order = new List<string>();
        private readonly object _orderGate = new object();

        private readonly Stopwatch _wall = Stopwatch.StartNew();
        private readonly DetectorOptions _opts;
        private readonly bool _enabled;

        private PerfTrace(DetectorOptions opts, bool enabled)
        {
            _opts    = opts;
            _enabled = enabled;
        }

        /// <summary>
        /// 开始一次统计。<see cref="DetectorOptions.ProfilePerformance"/> 关闭时返回的对象不记录任何东西
        /// （调用方不需要判空，写法与开启时完全一致）。
        /// </summary>
        /// <param name="opts">取日志回调与输出目录；可为 null（此时只统计、不输出）。</param>
        public static PerfTrace Start(DetectorOptions opts)
        {
            bool enabled = opts == null || opts.ProfilePerformance;
            return new PerfTrace(opts, enabled);
        }

        /// <summary>是否真的在统计（关闭时为空转）。</summary>
        public bool Enabled
        {
            get { return _enabled; }
        }

        /// <summary>从 <see cref="Start"/> 到现在的墙钟毫秒（不受 <see cref="Enabled"/> 影响）。</summary>
        public long WallMilliseconds
        {
            get { return _wall.ElapsedMilliseconds; }
        }

        /// <summary>
        /// 给一段代码计时：<c>using (perf.Step("检测")) { ... }</c>。
        /// 关闭统计时返回共享空对象，零分配。
        /// </summary>
        public IDisposable Step(string name)
        {
            if (!_enabled)
                return NullScope.Instance;

            return new StepScope(this, name);
        }

        /// <summary>手工累加一段耗时（用于已经自己算好 ms 的地方，例如并行子任务的汇总）。</summary>
        public void Add(string name, double elapsedMs)
        {
            if (!_enabled || string.IsNullOrEmpty(name))
                return;

            Bucket bucket = _buckets.GetOrAdd(name, _ => new Bucket());
            long ms = (long)Math.Round(elapsedMs, MidpointRounding.AwayFromZero);
            if (ms < 0)
                ms = 0;

            lock (bucket)
            {
                bucket.TotalMs += ms;
                bucket.Calls++;

                if (ms > bucket.MaxMs)
                    bucket.MaxMs = ms;
            }

            lock (_orderGate)
            {
                if (!_order.Contains(name))
                    _order.Add(name);
            }
        }

        /// <summary>按打点顺序取出各阶段累计耗时（毫秒）。</summary>
        public List<KeyValuePair<string, long>> Stages()
        {
            var list = new List<KeyValuePair<string, long>>();

            lock (_orderGate)
            {
                foreach (string name in _order)
                {
                    Bucket bucket;
                    if (_buckets.TryGetValue(name, out bucket))
                    {
                        long total;
                        lock (bucket)
                            total = bucket.TotalMs;

                        list.Add(new KeyValuePair<string, long>(name, total));
                    }
                }
            }

            return list;
        }

        /// <summary>一行摘要：<c>渲染 1.85s · 检测 4.20s · 导出 0.31s</c>。</summary>
        public string Summary()
        {
            List<KeyValuePair<string, long>> stages = Stages();
            if (stages.Count == 0)
                return "（无阶段数据）";

            var sb = new StringBuilder();

            foreach (KeyValuePair<string, long> stage in stages)
            {
                if (sb.Length > 0)
                    sb.Append(" · ");

                sb.Append(stage.Key).Append(' ').Append(FormatMilliseconds(stage.Value));
            }

            return sb.ToString();
        }

        /// <summary>
        /// 输出结果：一行 <c>[PERF]</c> 日志 + （可选）<c>&lt;输出目录&gt;\perf.txt</c>。
        /// <paramref name="writeFile"/> = false 时只打日志不落盘（不想在输出目录里多出小文件时用）。
        /// 批量模式每张图纸各有自己的输出目录，各写一份 <c>perf.txt</c> 互不覆盖，逐张排查正好用得上；
        /// 整批的横向对比看 <c>&lt;输出根目录&gt;\classify\perf_batch.csv</c>（见 <see cref="BatchRunner"/>）。
        /// </summary>
        /// <param name="title">标题（一般是图纸名 / 文件名），写进日志与文件首行。</param>
        /// <param name="writeFile">是否把明细写到 <c>&lt;输出目录&gt;\perf.txt</c>。</param>
        public void Report(string title, bool writeFile)
        {
            _wall.Stop();

            if (!_enabled)
                return;

            string name = string.IsNullOrEmpty(title) ? "本页" : title;

            if (_opts != null)
            {
                _opts.Log("[PERF] " + name + " 总 " + FormatMilliseconds(_wall.ElapsedMilliseconds)
                          + " · " + Summary());
            }

            if (!writeFile || _opts == null || string.IsNullOrEmpty(_opts.OutputDirectory))
                return;

            try
            {
                Directory.CreateDirectory(_opts.OutputDirectory);

                var sb = new StringBuilder();
                sb.AppendLine("# CadPartSplitter 阶段耗时（perf.txt）");
                sb.AppendLine("# 对象     : " + name);
                sb.AppendLine("# 生成时间 : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("# 总耗时   : " + FormatMilliseconds(_wall.ElapsedMilliseconds));
                sb.AppendLine("# 说明     : 各阶段互有重叠（并行执行），合计可能大于总耗时");
                sb.AppendLine();
                sb.AppendLine("阶段\t次数\t合计ms\t单次最长ms");

                foreach (KeyValuePair<string, long> stage in Stages())
                {
                    Bucket bucket;
                    if (!_buckets.TryGetValue(stage.Key, out bucket))
                        continue;

                    int calls;
                    long max;
                    lock (bucket)
                    {
                        calls = bucket.Calls;
                        max   = bucket.MaxMs;
                    }

                    sb.AppendLine(stage.Key + "\t" + calls + "\t" + stage.Value + "\t" + max);
                }

                File.WriteAllText(Path.Combine(_opts.OutputDirectory, "perf.txt"),
                                  sb.ToString(), new UTF8Encoding(true));
            }
            catch (Exception ex)
            {
                if (_opts != null)
                    _opts.Log("[WARN] 写 perf.txt 失败：" + ex.GetType().Name + "：" + ex.Message);
            }
        }

        /// <summary>把毫秒格式化成好读的 <c>850ms</c> / <c>1.85s</c>。</summary>
        public static string FormatMilliseconds(long ms)
        {
            if (ms < 1000)
                return ms.ToString(CultureInfo.InvariantCulture) + "ms";

            return (ms / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + "s";
        }

        /// <summary>单段计时（<see cref="Step"/> 的返回值），Dispose 时把耗时记进 <see cref="PerfTrace"/>。</summary>
        private sealed class StepScope : IDisposable
        {
            private readonly PerfTrace _owner;
            private readonly string _name;
            private readonly Stopwatch _watch;
            private bool _disposed;

            public StepScope(PerfTrace owner, string name)
            {
                _owner = owner;
                _name  = name;
                _watch = Stopwatch.StartNew();
            }

            public void Dispose()
            {
                if (_disposed)
                    return;

                _disposed = true;
                _watch.Stop();
                _owner.Add(_name, _watch.Elapsed.TotalMilliseconds);
            }
        }

        /// <summary>关闭统计时用的空对象（所有 Step 共用，避免分配）。</summary>
        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new NullScope();

            public void Dispose()
            {
            }
        }
    }

    /// <summary>
    /// 物理内存查询（kernel32 <c>GlobalMemoryStatusEx</c>）：并行度不能只看 CPU 核数 ——
    /// 300 DPI 的 A1 图纸单张在位图阶段就要 1 GB 上下（原图 209 MB + 灰度 / 二值 / 遮蔽 / 膨胀各几十 MB ×N），
    /// 16 核机器同时跑 16 张会把内存打爆、反而比串行更慢（换页）。
    /// 取不到（P/Invoke 失败 / 非 Windows）时返回 0，调用方按保守值处理。
    /// </summary>
    internal static class SystemMemory
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint  Length;
            public uint  MemoryLoad;
            public ulong TotalPhys;
            public ulong AvailPhys;
            public ulong TotalPageFile;
            public ulong AvailPageFile;
            public ulong TotalVirtual;
            public ulong AvailVirtual;
            public ulong AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

        /// <summary>当前可用物理内存（字节）；查询失败返回 0。</summary>
        public static ulong AvailableBytes()
        {
            try
            {
                var status = new MemoryStatusEx();
                status.Length = (uint)Marshal.SizeOf(typeof(MemoryStatusEx));

                if (GlobalMemoryStatusEx(ref status))
                    return status.AvailPhys;
            }
            catch (Exception)
            {
                // 查询失败按「未知」处理，调用方退回保守并行度
            }

            return 0;
        }
    }
}
