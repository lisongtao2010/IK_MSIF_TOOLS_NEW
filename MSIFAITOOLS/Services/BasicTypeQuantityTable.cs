using System;
using System.Collections.Generic;
using System.Globalization;

namespace MSIFAITOOLS.Services
{
    /// <summary>
    /// 基本図 的「タイプ名」員数表（<c>tables\table_NN.csv</c> 里表头是
    /// <c>タイプ名,A,A員数,B,B員数,C,C員数,…</c> 的那张表）。
    ///
    /// <para>
    /// <b>为什么需要它</b>：基本図 部品表的「員数」列写的不是数字，而是 <c>A</c>〜<c>E</c> 这种
    /// <b>タイプ別の員数コード</b>。实际件数要去这张表按「タイプ名」查
    /// （例：<c>縦枠</c> 員数 = <c>C</c> → <c>HH_NC95</c> / <c>HH_NC115</c> の <c>C員数</c> = <c>2</c> → 2 件）。
    /// </para>
    ///
    /// <para>
    /// <b>用途</b>：基本図 的左右拆条（<see cref="CmdPartAnalyzer.SplitLeftRightMemberRows"/>）——
    /// 「図紙上画了 2 件」的框部品才拆成 右 / 左，只画 1 件的保持 1 行
    /// （<c>上枠</c> 員数 = 1 / <c>薄下枠</c> 員数 = <c>A</c> = 1 → 不拆；
    /// <c>縦枠</c> 員数 = <c>C</c> = 2 / <c>縦枠_TN</c> 員数 = <c>D</c> = 2 → 拆）。
    /// </para>
    ///
    /// <para>
    /// <b>同一个代号在不同タイプ 下件数不同时</b>（例：<c>C</c> 既有 2 又有 4）当作「件数不明」，
    /// 不采用 —— 拆条宁可少拆也不拆错。多页的图按页分开记（<c>&lt;図番&gt;_P2</c> 的表只管第 2 页的行），
    /// 本页没有表时退回全页合并的结果。
    /// </para>
    ///
    /// <para>
    /// 读不到这张表（没有 <c>tables</c> 目录 / 表头不含「タイプ名」）时 <see cref="IsEmpty"/> = true，
    /// 此时任何行都不拆（員数 是代号，判断不出 1 件还是 2 件）。
    /// </para>
    /// </summary>
    internal sealed class BasicTypeQuantityTable
    {
        /// <summary>表头里「タイプ名」列的列名。</summary>
        public const string TypeNameHeaderText = "タイプ名";

        /// <summary>件数列的列名后缀：<c>A員数</c> / <c>C員数</c>（前缀 1 个字 = 部品表「員数」列里写的代号）。</summary>
        public const string QuantityHeaderSuffix = "員数";

        /// <summary>找表头时最多向下扫的行数（タイプ名 員数表 的表头正常在第 1 行）。</summary>
        private const int HeaderScanRows = 10;

        /// <summary>页 → （員数コード → 件数）。代号已按 NFKC 归一化 + 大写。</summary>
        private readonly Dictionary<int, Dictionary<string, int>> _countsByPage =
            new Dictionary<int, Dictionary<string, int>>();

        /// <summary>
        /// 全页合并的（員数コード → 件数）：本页没有表 / 本页表里没有这个代号时兜底用。
        /// 各页件数不一致的代号不放入。
        /// </summary>
        private readonly Dictionary<string, int> _countsAnyPage =
            new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>是否一张タイプ名 員数表 都没读到（此时 <see cref="ResolvePieceCount"/> 一律返回 <c>null</c>）。</summary>
        public bool IsEmpty
        {
            get { return _countsByPage.Count == 0 && _countsAnyPage.Count == 0; }
        }

        /// <summary>
        /// 从该図番 的部品表来源里找タイプ名 員数表 并读进来
        /// （只认 <c>tables\table_NN.csv</c>，见 <see cref="CmdPartSource.ScanHeader"/>）。
        /// 读不到时返回 <see cref="IsEmpty"/> = true 的空表（不抛异常）。
        /// </summary>
        /// <param name="sources">该図番 的部品表来源清单（<see cref="CmdPartAnalyzer.LocateTableSources"/> 的结果）。</param>
        /// <param name="notes">读取过程中的提示（可 <c>null</c>）。</param>
        public static BasicTypeQuantityTable LoadFor(IList<CmdPartSource> sources, IList<string> notes)
        {
            BasicTypeQuantityTable table = new BasicTypeQuantityTable();

            if (sources == null || sources.Count == 0)
            {
                return table;
            }

            // 页 → （代号 → 出现过的件数）。同一页里同一个代号出现 2 种件数 → 不明（不采用）
            Dictionary<int, Dictionary<string, SortedSet<int>>> collected =
                new Dictionary<int, Dictionary<string, SortedSet<int>>>();

            foreach (CmdPartSource source in sources)
            {
                // タイプ名 員数表 只存在于 tables\table_NN.csv（规范清单里没有这种表）
                if (source == null || !source.ScanHeader)
                {
                    continue;
                }

                string label = System.IO.Path.GetFileName(source.FilePath);
                List<string[]> rows;

                try
                {
                    rows = CmdPartAnalyzer.ReadCsv(source.FilePath);
                }
                catch (Exception ex)
                {
                    AddNote(notes, label + "：タイプ名員数表的读取失败（" + ex.GetType().Name + "：" +
                        ex.Message + "），已跳过");

                    continue;
                }

                Dictionary<string, SortedSet<int>> counts;

                if (!TryReadCounts(rows, out counts))
                {
                    continue;
                }

                Dictionary<string, SortedSet<int>> pageCounts;

                if (!collected.TryGetValue(source.Page, out pageCounts))
                {
                    pageCounts = new Dictionary<string, SortedSet<int>>(StringComparer.Ordinal);
                    collected.Add(source.Page, pageCounts);
                }

                MergeCounts(pageCounts, counts);

                AddNote(notes, string.Format("{0}（第 {1} 页）：タイプ名員数表 {2}", label, source.Page,
                    DescribeCounts(counts)));
            }

            foreach (KeyValuePair<int, Dictionary<string, SortedSet<int>>> page in collected)
            {
                Dictionary<string, int> resolved = ResolveUniqueCounts(page.Value);

                if (resolved.Count > 0)
                {
                    table._countsByPage.Add(page.Key, resolved);
                }
            }

            // 全页合并：各页件数不一致的代号不放入（见 ResolveUniqueCounts）
            Dictionary<string, SortedSet<int>> allCounts =
                new Dictionary<string, SortedSet<int>>(StringComparer.Ordinal);

            foreach (KeyValuePair<int, Dictionary<string, SortedSet<int>>> page in collected)
            {
                MergeCounts(allCounts, page.Value);
            }

            Dictionary<string, int> anyPage = ResolveUniqueCounts(allCounts);

            foreach (KeyValuePair<string, int> pair in anyPage)
            {
                table._countsAnyPage.Add(pair.Key, pair.Value);
            }

            return table;
        }

        /// <summary>
        /// 把部品表「員数」列的值换成实际件数：
        /// <list type="bullet">
        ///   <item>直接写数字（<c>2</c> / <c>2本</c>）→ 该数字；</item>
        ///   <item>类型代号（<c>C</c>）→ 本页タイプ名 員数表 的件数，本页没有时用全页合并的结果；</item>
        ///   <item><c>-</c> / 空 / 表里没有这个代号 → <c>null</c>（件数不明）。</item>
        /// </list>
        /// </summary>
        /// <param name="page">部品行所在的页码（第 1 页 = 1）。</param>
        /// <param name="quantityText">部品表「員数」列的原文。</param>
        public int? ResolvePieceCount(int page, string quantityText)
        {
            if (string.IsNullOrWhiteSpace(quantityText))
            {
                return null;
            }

            string code = MemberPartCatalogLoader.NormalizeKey(quantityText);

            if (code.Length == 0)
            {
                return null;
            }

            // 員数 が数字で書かれている表（2 / 2本）はそのまま件数（タイプ名員数表 が無くても分かる）
            int count;

            if (TryParseCount(code, out count))
            {
                return count;
            }

            if (IsEmpty)
            {
                return null;
            }

            // 类型代号 は 1 个字（A / B / C / D / E …）
            if (code.Length != 1 || !char.IsLetterOrDigit(code[0]))
            {
                return null;
            }

            int value;
            Dictionary<string, int> pageCounts;

            if (_countsByPage.TryGetValue(page, out pageCounts) && pageCounts.TryGetValue(code, out value))
            {
                return value;
            }

            return _countsAnyPage.TryGetValue(code, out value) ? value : (int?)null;
        }

        /// <summary>
        /// 读到的件数一览（日志用）：<c>A=1 / B=1 / C=2 / D=2 / E=2</c>；空表返回空串。
        /// </summary>
        public string Describe()
        {
            if (_countsAnyPage.Count == 0)
            {
                return string.Empty;
            }

            List<string> codes = new List<string>(_countsAnyPage.Keys);

            codes.Sort(StringComparer.Ordinal);

            List<string> texts = new List<string>();

            foreach (string code in codes)
            {
                texts.Add(code + "=" + _countsAnyPage[code].ToString(CultureInfo.InvariantCulture));
            }

            return string.Join(" / ", texts.ToArray());
        }

        /// <summary>
        /// 从一张表格 CSV 里读「員数コード → 件数」：
        /// 表头里同时有「タイプ名」和 <c>X員数</c>（X = 1 个字）时才算，否则返回 <c>false</c>
        /// （这张表不是タイプ名 員数表，如 <c>W呼称 / W1員数</c> 的尺寸表）。
        /// </summary>
        private static bool TryReadCounts(List<string[]> rows, out Dictionary<string, SortedSet<int>> counts)
        {
            counts = new Dictionary<string, SortedSet<int>>(StringComparer.Ordinal);

            if (rows == null || rows.Count == 0)
            {
                return false;
            }

            int headerRowIndex = FindHeaderRowIndex(rows);

            if (headerRowIndex < 0)
            {
                return false;
            }

            string[] header = rows[headerRowIndex];
            List<KeyValuePair<int, string>> quantityColumns = new List<KeyValuePair<int, string>>();

            for (int c = 0; c < header.Length; c++)
            {
                string code;

                if (TryGetQuantityCode(CmdPartAnalyzer.Normalize(header[c]), out code))
                {
                    quantityColumns.Add(new KeyValuePair<int, string>(c, code));
                }
            }

            if (quantityColumns.Count == 0)
            {
                return false;
            }

            for (int r = headerRowIndex + 1; r < rows.Count; r++)
            {
                string[] row = rows[r];

                if (CmdPartAnalyzer.IsEmptyRow(row))
                {
                    continue;
                }

                foreach (KeyValuePair<int, string> column in quantityColumns)
                {
                    int count;

                    if (!TryParseCount(CmdPartAnalyzer.Cell(row, column.Key), out count))
                    {
                        continue;
                    }

                    SortedSet<int> values;

                    if (!counts.TryGetValue(column.Value, out values))
                    {
                        values = new SortedSet<int>();
                        counts.Add(column.Value, values);
                    }

                    values.Add(count);
                }
            }

            return counts.Count > 0;
        }

        /// <summary>
        /// 在前 <see cref="HeaderScanRows"/> 行里找表头行：同一行既有「タイプ名」又有 <c>X員数</c>。
        /// 找不到返回 -1（这张表不是タイプ名 員数表）。
        /// </summary>
        private static int FindHeaderRowIndex(IList<string[]> rows)
        {
            if (rows == null || rows.Count == 0)
            {
                return -1;
            }

            int limit = Math.Min(rows.Count, HeaderScanRows);

            for (int r = 0; r < limit; r++)
            {
                string[] row = rows[r];

                if (row == null)
                {
                    continue;
                }

                bool hasTypeName = false;
                bool hasQuantity = false;

                foreach (string cell in row)
                {
                    string text = CmdPartAnalyzer.Normalize(cell);

                    if (text.Length == 0)
                    {
                        continue;
                    }

                    if (string.Equals(text, TypeNameHeaderText, StringComparison.Ordinal))
                    {
                        hasTypeName = true;

                        continue;
                    }

                    string code;

                    if (TryGetQuantityCode(text, out code))
                    {
                        hasQuantity = true;
                    }
                }

                if (hasTypeName && hasQuantity)
                {
                    return r;
                }
            }

            return -1;
        }

        /// <summary>
        /// 表头 <c>C員数</c> → 代号 <c>C</c>：必须以「員数」结尾，前面的部分<b>正好 1 个字</b>
        /// （<c>W1員数</c> / <c>W2員数</c> 这种尺寸表的列不算），且是字母或数字。
        /// </summary>
        private static bool TryGetQuantityCode(string headerText, out string code)
        {
            code = string.Empty;

            if (string.IsNullOrEmpty(headerText) ||
                !headerText.EndsWith(QuantityHeaderSuffix, StringComparison.Ordinal))
            {
                return false;
            }

            string prefix = headerText.Substring(0, headerText.Length - QuantityHeaderSuffix.Length);

            if (prefix.Length != 1 || !char.IsLetterOrDigit(prefix[0]))
            {
                return false;
            }

            code = MemberPartCatalogLoader.NormalizeKey(prefix);

            return code.Length == 1;
        }

        /// <summary>
        /// 单元格 → 件数：<b>先頭の数字</b>を件数とみなす（<c>2</c> / <c>2本</c>）。
        /// <c>-</c> / 空 / 数字で始まらない値（そのタイプでは使わない）は <c>false</c>。
        /// </summary>
        private static bool TryParseCount(string value, out int count)
        {
            count = 0;

            string text = MemberPartCatalogLoader.NormalizeKey(value);

            if (text.Length == 0)
            {
                return false;
            }

            int digits = 0;

            while (digits < text.Length && char.IsDigit(text[digits]))
            {
                digits++;
            }

            if (digits == 0)
            {
                return false;
            }

            if (!int.TryParse(text.Substring(0, digits), NumberStyles.Integer, CultureInfo.InvariantCulture,
                out count))
            {
                return false;
            }

            return count > 0;
        }

        /// <summary>同一个代号出现过 2 种以上件数时当作「不明」丢掉，只留件数唯一确定的代号。</summary>
        private static Dictionary<string, int> ResolveUniqueCounts(Dictionary<string, SortedSet<int>> counts)
        {
            Dictionary<string, int> resolved = new Dictionary<string, int>(StringComparer.Ordinal);

            if (counts == null)
            {
                return resolved;
            }

            foreach (KeyValuePair<string, SortedSet<int>> pair in counts)
            {
                if (pair.Value == null || pair.Value.Count != 1)
                {
                    continue;
                }

                foreach (int value in pair.Value)
                {
                    resolved.Add(pair.Key, value);
                }
            }

            return resolved;
        }

        /// <summary>把一张表的「代号 → 件数集合」并进汇总（件数集合取并集）。</summary>
        private static void MergeCounts(Dictionary<string, SortedSet<int>> target,
            Dictionary<string, SortedSet<int>> source)
        {
            if (target == null || source == null)
            {
                return;
            }

            foreach (KeyValuePair<string, SortedSet<int>> pair in source)
            {
                SortedSet<int> values;

                if (!target.TryGetValue(pair.Key, out values))
                {
                    values = new SortedSet<int>();
                    target.Add(pair.Key, values);
                }

                if (pair.Value != null)
                {
                    values.UnionWith(pair.Value);
                }
            }
        }

        /// <summary>日志用：<c>A=1 / C=2</c> 这种写法（件数不明的不列）。</summary>
        private static string DescribeCounts(Dictionary<string, SortedSet<int>> counts)
        {
            Dictionary<string, int> resolved = ResolveUniqueCounts(counts);

            if (resolved.Count == 0)
            {
                return "（件数不明）";
            }

            List<string> codes = new List<string>(resolved.Keys);

            codes.Sort(StringComparer.Ordinal);

            List<string> texts = new List<string>();

            foreach (string code in codes)
            {
                texts.Add(code + "=" + resolved[code].ToString(CultureInfo.InvariantCulture));
            }

            return string.Join(" / ", texts.ToArray());
        }

        /// <summary>提示加进列表（<paramref name="notes"/> 为 <c>null</c> 时什么都不做）。</summary>
        private static void AddNote(IList<string> notes, string message)
        {
            if (notes != null && !string.IsNullOrEmpty(message))
            {
                notes.Add(message);
            }
        }
    }
}
