using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace MSIFAITOOLS.Services
{
    /// <summary>
    /// 分项耗时统计器：<b>零依赖</b>（只用 .NET Framework 自带的 <see cref="Stopwatch"/>），
    /// 用来回答「这次批量处理，时间到底花在哪一步」。
    ///
    /// <para>
    /// 用法一（推荐，异常安全，Dispose 时自动累加）：
    /// <code>
    /// using (PerfTrace.Current.Step("第1步 装配图部品入库"))
    /// {
    ///     // 被测代码
    /// }
    /// </code>
    /// </para>
    /// <para>
    /// 用法二（把结果落盘成 CSV，UTF-8 BOM，Excel 双击即可打开）：
    /// <code>
    /// PerfTrace.Current.SaveTo(Path.Combine(outputDirectory, "perf.csv"));
    /// PerfTrace.Current.Reset();
    /// </code>
    /// </para>
    ///
    /// <para>
    /// 特性：
    /// <list type="bullet">
    ///   <item>同名步骤可重复调用，自动累加「次数 / 总耗时」，并算出平均耗时；</item>
    ///   <item><b>多线程安全</b>（内部一把锁，只包住字典累加，不含被测代码）；</item>
    ///   <item><see cref="Enabled"/> = false 时 <see cref="Step"/> 返回共享的空作用域，
    ///         连对象分配都省掉，可以留在生产代码里长期不摘除；</item>
    ///   <item>步骤可以嵌套（如「第0步」内部再包「AI请求」）——这种时候各自的耗时是包含关系，
    ///         CSV 里的 share 列会在嵌套层重复计算，<b>只看 total_ms 列即可</b>。</item>
    /// </list>
    /// </para>
    ///
    /// <para>
    /// 建议埋点位置见仓库根目录 <c>性能优化_量化分析与基线报告.md</c> 第 5 节
    /// （AI请求 / AI调用 / DB写入 / 第0~6步）。
    /// </para>
    /// </summary>
    internal sealed class PerfTrace
    {
        /// <summary>进程内共享实例（懒加载，第一次访问时才创建）。</summary>
        private static readonly Lazy<PerfTrace> LazyCurrent =
            new Lazy<PerfTrace>(delegate { return new PerfTrace(); }, true);

        /// <summary>进程内共享的统计器。</summary>
        public static PerfTrace Current
        {
            get { return LazyCurrent.Value; }
        }

        /// <summary>
        /// 是否采集。设为 false 后 <see cref="Step"/> 立即变成几乎零开销的空操作
        /// （适合「平时关掉、排障时打开」的现场）。
        /// </summary>
        public bool Enabled { get; set; }

        /// <summary>累加时的锁（只包住字典操作，不包含被测代码）。</summary>
        private readonly object _gate = new object();

        /// <summary>步骤名 → 次数与累计 Tick（顺序由 <see cref="Snapshot"/> 按总耗时重排）。</summary>
        private readonly Dictionary<string, Entry> _entries =
            new Dictionary<string, Entry>(StringComparer.Ordinal);

        private PerfTrace()
        {
            // 默认开启：埋点语句留在代码里也不会影响正常使用（Step 本身只是一次 Stopwatch.GetTimestamp）
            Enabled = true;
        }

        /// <summary>开始计时一个步骤；Dispose 时把耗时累加进去。</summary>
        /// <param name="name">步骤名（建议固定文案，便于多次运行横向比较）。</param>
        public IDisposable Step(string name)
        {
            if (!Enabled || string.IsNullOrEmpty(name))
            {
                return EmptyScope.Instance;
            }

            return new Scope(this, name, Stopwatch.GetTimestamp());
        }

        /// <summary>对一段代码计时并返回它的返回值（不想写 using 时用这个）。</summary>
        public T Measure<T>(string name, Func<T> action)
        {
            if (action == null)
            {
                throw new ArgumentNullException("action");
            }

            using (Step(name))
            {
                return action();
            }
        }

        /// <summary>清空全部统计（开始新一次批处理前调一次）。</summary>
        public void Reset()
        {
            lock (_gate)
            {
                _entries.Clear();
            }
        }

        /// <summary>某个步骤的累计耗时（毫秒）；没采集到该步骤时返回 0。</summary>
        public double GetTotalMilliseconds(string name)
        {
            lock (_gate)
            {
                Entry entry;

                return !string.IsNullOrEmpty(name) && _entries.TryGetValue(name, out entry)
                    ? TicksToMilliseconds(entry.Ticks)
                    : 0.0;
            }
        }

        /// <summary>当前统计快照，按累计耗时从大到小排序（谁最费时间一目了然）。</summary>
        public IList<PerfEntry> Snapshot()
        {
            List<KeyValuePair<string, Entry>> raw = new List<KeyValuePair<string, Entry>>();

            lock (_gate)
            {
                raw.AddRange(_entries);
            }

            raw.Sort(delegate(KeyValuePair<string, Entry> left, KeyValuePair<string, Entry> right)
            {
                return right.Value.Ticks.CompareTo(left.Value.Ticks);
            });

            long totalTicks = 0;

            foreach (KeyValuePair<string, Entry> pair in raw)
            {
                totalTicks += pair.Value.Ticks;
            }

            List<PerfEntry> result = new List<PerfEntry>(raw.Count);

            foreach (KeyValuePair<string, Entry> pair in raw)
            {
                double milliseconds = TicksToMilliseconds(pair.Value.Ticks);

                result.Add(new PerfEntry(
                    pair.Key,
                    pair.Value.Count,
                    milliseconds,
                    pair.Value.Count == 0 ? 0.0 : milliseconds / pair.Value.Count,
                    totalTicks == 0 ? 0.0 : (double)pair.Value.Ticks * 100.0 / totalTicks));
            }

            return result;
        }

        /// <summary>统计结果的 CSV 文本（列：name,count,total_ms,avg_ms,share）。</summary>
        public string ToCsv()
        {
            StringBuilder builder = new StringBuilder();

            builder.AppendLine("name,count,total_ms,avg_ms,share");

            foreach (PerfEntry entry in Snapshot())
            {
                builder.Append(EscapeCsv(entry.Name)).Append(',')
                       .Append(entry.Count.ToString(CultureInfo.InvariantCulture)).Append(',')
                       .Append(Number(entry.TotalMilliseconds)).Append(',')
                       .Append(Number(entry.AverageMilliseconds)).Append(',')
                       .Append(Number(entry.SharePercent)).Append('%')
                       .AppendLine();
            }

            return builder.ToString();
        }

        /// <summary>
        /// 把统计写成 CSV 文件（UTF-8 <b>带 BOM</b>，Excel 双击不乱码）；目录不存在时自动创建。
        /// </summary>
        /// <param name="path">CSV 完整路径或相对路径。</param>
        public void SaveTo(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            string fullPath = path.Trim();
            string folder = Path.GetDirectoryName(fullPath);

            if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
            }

            File.WriteAllText(fullPath, ToCsv(), new UTF8Encoding(true));
        }

        /// <summary>把统计排成便于直接写进【运行日志】的文本（每个步骤一行）。</summary>
        public override string ToString()
        {
            IList<PerfEntry> entries = Snapshot();

            if (entries.Count == 0)
            {
                return "（未采集到耗时数据）";
            }

            StringBuilder builder = new StringBuilder();

            foreach (PerfEntry entry in entries)
            {
                builder.AppendFormat(CultureInfo.InvariantCulture,
                    "{0}：{1} 次 / 共 {2} ms / 平均 {3} ms / {4}%",
                    entry.Name, entry.Count, Number(entry.TotalMilliseconds),
                    Number(entry.AverageMilliseconds), Number(entry.SharePercent))
                    .AppendLine();
            }

            return builder.ToString();
        }

        private static string Number(double value)
        {
            return value.ToString("F1", CultureInfo.InvariantCulture);
        }

        private static string EscapeCsv(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            if (value.IndexOf(',') < 0 && value.IndexOf('"') < 0 &&
                value.IndexOf('\r') < 0 && value.IndexOf('\n') < 0)
            {
                return value;
            }

            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        private static double TicksToMilliseconds(long ticks)
        {
            return (double)ticks * 1000.0 / Stopwatch.Frequency;
        }

        private void Add(string name, long ticks)
        {
            if (ticks < 0)
            {
                ticks = 0;
            }

            lock (_gate)
            {
                Entry entry;

                if (!_entries.TryGetValue(name, out entry))
                {
                    entry = new Entry();
                    _entries.Add(name, entry);
                }

                entry.Count++;
                entry.Ticks += ticks;
            }
        }

        /// <summary>
        /// 一个计时段。<b>必须在 using 里用</b>：Dispose 时才把耗时累加进去，
        /// 所以被测代码抛异常也不会漏记（异常路径的耗时同样有效）。
        /// </summary>
        private sealed class Scope : IDisposable
        {
            private readonly PerfTrace _owner;

            private readonly string _name;

            private readonly long _startTimestamp;

            private bool _disposed;

            public Scope(PerfTrace owner, string name, long startTimestamp)
            {
                _owner = owner;
                _name = name;
                _startTimestamp = startTimestamp;
            }

            public void Dispose()
            {
                // 重复 Dispose 不重复累加（using + 手动 Dispose 混用也安全）
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _owner.Add(_name, Stopwatch.GetTimestamp() - _startTimestamp);
            }
        }

        /// <summary>采集关闭时的空作用域（共享单例，不分配对象）。</summary>
        private sealed class EmptyScope : IDisposable
        {
            public static readonly EmptyScope Instance = new EmptyScope();

            private EmptyScope()
            {
            }

            public void Dispose()
            {
            }
        }

        /// <summary>一个步骤的累加值（可变引用类型，避免每次累加都装箱）。</summary>
        private sealed class Entry
        {
            public long Count;

            public long Ticks;
        }
    }

    /// <summary>
    /// <see cref="PerfTrace.Snapshot"/> 的一行：某个步骤被计了多少次、总共花了多久。
    /// </summary>
    internal sealed class PerfEntry
    {
        public PerfEntry(string name, long count, double totalMilliseconds, double averageMilliseconds,
            double sharePercent)
        {
            Name = name ?? string.Empty;
            Count = count;
            TotalMilliseconds = totalMilliseconds;
            AverageMilliseconds = averageMilliseconds;
            SharePercent = sharePercent;
        }

        /// <summary>步骤名（埋点时给的名字）。</summary>
        public string Name { get; private set; }

        /// <summary>被计时的次数。</summary>
        public long Count { get; private set; }

        /// <summary>累计耗时（毫秒）。</summary>
        public double TotalMilliseconds { get; private set; }

        /// <summary>平均每次耗时（毫秒）。</summary>
        public double AverageMilliseconds { get; private set; }

        /// <summary>
        /// 占「全部步骤累计耗时之和」的百分比。
        /// 步骤有嵌套时（如「第0步」里包着「AI请求」）会重复计算，可能超过 100% —— 仅供参考。
        /// </summary>
        public double SharePercent { get; private set; }
    }
}
