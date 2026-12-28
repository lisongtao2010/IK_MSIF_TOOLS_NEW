using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MSIFAITOOLS.Services
{
    /// <summary>
    /// 【CMD 分析】第 1 步（<b>加工図</b> 专用；<see cref="CmdPartAnalyzer"/> 的加工図 版）：
    /// 从 CadPartSplitter 落盘的原始表格 <c>tables\table_NN.csv</c> 里把加工図 的部品表拼出来。
    ///
    /// <para>
    /// 加工図 的图面上有<b>两张</b>要合起来的表：
    /// </para>
    /// <list type="number">
    ///   <item><b>見込み表</b>：表头里含「見込み」的那张（例：<c>見込み / a / b / c / ｄ</c>；
    ///     行 = <c>NC95</c> / <c>NC115</c> …，从上到下由小到大）；</item>
    ///   <item><b>不带标题的部品表</b>：表題欄里竖着排的几行（<b>没有表头行</b>），每行有
    ///     「部品名（末尾 = 見込み，例 <c>鴨居NC180</c>）」「材質・規格（例 <c>MDF+HPJシート</c>）」
    ///     「部品図番（例 <c>MD-07676</c>）」，从上到下由大到小（与見込み表相反）。</item>
    /// </list>
    /// <para>
    /// 两张表<b>反序配对</b>：見込み表第 1 行 ↔ 部品表最后 1 行
    /// （<c>NC95 ↔ 鴨居NC95 / MD-07672</c>、…、<c>NC180 ↔ 鴨居NC180 / MD-07676</c>）。
    /// 反序配对到的行如果部品名 末尾不是这个見込み（行数 / 顺序不一致），改按「部品名 末尾 = 見込み」
    /// 在部品表行里找，并在日志里记一条提示。
    /// </para>
    /// <para>
    /// <b>切断公式</b>：取見込み表里表头含「切断公式」的那一列；見込み表没有这一列时留空（画面上手工填）。
    /// <b>H下限 / H上限 / W下限 / W上限 / 数量 / 使い分け / 特注 / 参照先</b> 在加工図 的 PDF 里没有对应值，
    /// 一律留空（画面上可手工录入）。
    /// </para>
    /// <para>
    /// 只读 <c>tables\table_NN.csv</c>（CadPartSplitter 的输出位置由
    /// <see cref="CmdPartAnalyzer.LocateTableSources"/> 定位）；没有 <c>tables</c> 目录时读不到任何表，
    /// 返回 0 条（由调用方记「未读到部品明细」的警告）。
    /// </para>
    /// </summary>
    internal sealed class CmdMachiningPartAnalyzer
    {
        /// <summary>見込み表的表头文字（拿去在表头行里找列）。</summary>
        public const string MitokomiHeader = "見込み";

        /// <summary>切断公式的表头文字（見込み表里有这一列就一起读，没有就留空）。</summary>
        public const string CutFormulaHeader = "切断公式";

        /// <summary>找見込み表表头时最多向下扫的行数（与 <see cref="CmdPartAnalyzer"/> 的表头扫描一致）。</summary>
        private const int HeaderScanRows = 5;

        /// <summary>「部品コード」的最短 / 最长长度（不在这个范围内的一律不当作部品コード）。</summary>
        private const int MinPartCodeLength = 3;

        private const int MaxPartCodeLength = 20;

        /// <summary>归一化后的「見込み」表头（比较用）。</summary>
        private static readonly string MitokomiKey = NormalizeKey(MitokomiHeader);

        /// <summary>归一化后的「切断公式」表头片段（比较用）。</summary>
        private static readonly string CutFormulaKey = NormalizeKey(CutFormulaHeader);

        /// <summary>一页里的一张表格文件（<c>tables\table_NN.csv</c>）。</summary>
        private sealed class TableFile
        {
            public TableFile(string filePath, string label, List<string[]> rows)
            {
                FilePath = filePath;
                Label = label;
                Rows = rows;
            }

            /// <summary>表格文件的完整路径。</summary>
            public string FilePath { get; private set; }

            /// <summary>日志里用的名字（文件名）。</summary>
            public string Label { get; private set; }

            /// <summary>表格的原始格子矩阵（一格一列，一行一记录）。</summary>
            public List<string[]> Rows { get; private set; }
        }

        /// <summary>見込み表里的一行（見込み + 切断公式）。</summary>
        private sealed class MitokomiRow
        {
            /// <summary>見込み（如 <c>NC95</c>）。</summary>
            public string Value;

            /// <summary>切断公式（見込み表没有这一列时为空）。</summary>
            public string CutFormula;

            /// <summary>所在页码。</summary>
            public int Page;

            /// <summary>来源表格文件（見込み表那张）。</summary>
            public string SourceFile;
        }

        /// <summary>不带标题的部品表里的一行（部品名 + 部品コード）。</summary>
        private sealed class PartListRow
        {
            /// <summary>部品名（如 <c>鴨居NC180</c>）。</summary>
            public string PartName;

            /// <summary>部品コード（如 <c>MD-07676</c>）。</summary>
            public string PartCode;

            /// <summary>部品名 末尾匹配到的見込み（原文）。</summary>
            public string MitokomiValue;

            /// <summary>所在页码。</summary>
            public int Page;

            /// <summary>来源表格文件（部品表那张）。</summary>
            public string SourceFile;
        }

        /// <summary>
        /// 解析一份<b>加工図</b> PDF 的全部 <paramref name="sources"/>，返回部品基本信息列表
        /// （見込み / 部品コード / 部品名 / 切断公式；其余列留空，画面上可手工录入）。
        /// </summary>
        /// <param name="pdfFilePath">PDF 完整路径（取図番、写入来源）。</param>
        /// <param name="sources">该 PDF 的表格来源清单（<see cref="CmdPartAnalyzer.LocateTableSources"/>）。</param>
        /// <param name="sourceKind">「数据来源」值（<see cref="PartSourceKind.CmdMachining"/>）。</param>
        /// <param name="sourceTag">「来源标识」值（<see cref="PartSourceTag.CmdMachining"/>；不写进行里 —— 与基本図 一样，
        /// 「参照元」列要留给画面「参照先」的值，见下）。</param>
        public CmdPartAnalysisResult Analyze(string pdfFilePath, IList<CmdPartSource> sources,
            string sourceKind, string sourceTag)
        {
            if (sources == null || sources.Count == 0)
            {
                throw new ArgumentException("没有可读取的部品表文件（" + CmdPartAnalyzer.TablesFolderName +
                    "\\table_*.csv）。", nameof(sources));
            }

            string drawingNo = string.IsNullOrWhiteSpace(pdfFilePath)
                ? string.Empty
                : Path.GetFileNameWithoutExtension(pdfFilePath);

            List<string> notes = new List<string>();
            List<PartBasicInfo> parts = new List<PartBasicInfo>();

            Dictionary<int, List<TableFile>> tablesByPage = LoadTables(sources, notes);
            List<int> pages = new List<int>(tablesByPage.Keys);
            pages.Sort();

            int number = 0;

            foreach (int page in pages)
            {
                List<TableFile> tables = tablesByPage[page];
                List<MitokomiRow> mitokomiRows = new List<MitokomiRow>();

                foreach (TableFile table in tables)
                {
                    CollectMitokomiRows(table, page, mitokomiRows, notes);
                }

                if (mitokomiRows.Count == 0)
                {
                    continue;
                }

                List<PartListRow> partRows = CollectPartListRows(tables, mitokomiRows, page, notes);

                if (partRows.Count == 0)
                {
                    notes.Add(string.Format(
                        "第 {0} 页：找到了見込み表（{1} 行），但没有找到「不带标题的部品表」行" +
                        "（部品名 末尾 = 見込み 且 有部品コード 的行）→ 部品名 / 部品コード 留空",
                        page, mitokomiRows.Count));
                }
                else if (partRows.Count != mitokomiRows.Count)
                {
                    notes.Add(string.Format(
                        "第 {0} 页：見込み表 {1} 行 / 部品表 {2} 行 —— 行数不一致，按反序配对（多出来的行不配对）",
                        page, mitokomiRows.Count, partRows.Count));
                }

                List<PartListRow> paired = PairRows(mitokomiRows, partRows, page, notes);

                for (int index = 0; index < mitokomiRows.Count; index++)
                {
                    number++;

                    MitokomiRow mitokomi = mitokomiRows[index];
                    PartListRow match = paired[index];

                    PartBasicInfo part = new PartBasicInfo(drawingNo, page, number,
                        match == null ? string.Empty : match.PartName,
                        string.Empty,                       // 部品図番（加工図 的部品表には無い）
                        string.Empty,                       // 区分
                        string.Empty,                       // 数量
                        string.Empty,                       // 基本寸法
                        string.Empty,                       // 切断寸法
                        match == null ? string.Empty : match.PartCode);

                    part.SourceKind = sourceKind ?? string.Empty;
                    // 「参照先」（DB「参照元」列）由画面手工填：不能先放来源简称「加工図」
                    // （否则没有参照先 的行会把简称写进「参照元」，与基本図 同一套规则，
                    //  见 CmdPartAnalyzer.Analyze 里同样的注释）
                    part.SourceTag = string.Empty;
                    part.SourceFile = mitokomi.SourceFile;
                    part.PdfFile = pdfFilePath ?? string.Empty;
                    part.Mitokomi = mitokomi.Value;
                    part.CutFormula = mitokomi.CutFormula;

                    parts.Add(part);
                }

                notes.Add(string.Format(
                    "第 {0} 页：見込み表 {1} 行 ↔ 部品表 {2} 行 → 反序配对 {3} 条",
                    page, mitokomiRows.Count, partRows.Count, mitokomiRows.Count));
            }

            return new CmdPartAnalysisResult(drawingNo, parts.AsReadOnly(),
                new List<string>(notes).AsReadOnly(), new List<CmdPartSource>(sources).AsReadOnly());
        }

        /// <summary>按页码把全部来源文件读出来（读失败的跳过并记提示；读法 = <see cref="CmdPartAnalyzer.ReadCsv"/>）。</summary>
        private static Dictionary<int, List<TableFile>> LoadTables(IList<CmdPartSource> sources, List<string> notes)
        {
            Dictionary<int, List<TableFile>> byPage = new Dictionary<int, List<TableFile>>();

            foreach (CmdPartSource source in sources)
            {
                if (source == null || string.IsNullOrWhiteSpace(source.FilePath))
                {
                    continue;
                }

                string label = Path.GetFileName(source.FilePath);
                List<string[]> rows;

                try
                {
                    rows = CmdPartAnalyzer.ReadCsv(source.FilePath);
                }
                catch (Exception ex)
                {
                    notes.Add(label + "：读取失败（" + ex.GetType().Name + "：" + ex.Message + "），已跳过");

                    continue;
                }

                if (rows.Count == 0)
                {
                    continue;
                }

                List<TableFile> list;

                if (!byPage.TryGetValue(source.Page, out list))
                {
                    list = new List<TableFile>();
                    byPage[source.Page] = list;
                }

                list.Add(new TableFile(source.FilePath, label, rows));
            }

            return byPage;
        }

        /// <summary>
        /// 在这张表里找<b>見込み表</b>：前 <see cref="HeaderScanRows"/> 行里有一格 = 「見込み」的那一行就是表头，
        /// 从那一列（= 見込み）往下把各行读出来；表头里含「切断公式」的列（有的话）一起读。
        /// 表头里没有「見込み」的表（部品表 / 表題欄 等）什么都不做。
        /// </summary>
        private static void CollectMitokomiRows(TableFile table, int page, List<MitokomiRow> rows,
            List<string> notes)
        {
            if (table == null || table.Rows == null || table.Rows.Count == 0)
            {
                return;
            }

            int headerRowIndex = -1;
            int mitokomiColumn = -1;
            int headerLimit = Math.Min(table.Rows.Count, HeaderScanRows);

            for (int r = 0; r < headerLimit && headerRowIndex < 0; r++)
            {
                string[] row = table.Rows[r];

                if (row == null)
                {
                    continue;
                }

                for (int c = 0; c < row.Length; c++)
                {
                    // 表头写成「見込み」「見込み寸法」…都算（需求写的是「表头含見込み」；
                    // 和下面「切断公式」的判法一致 —— 以前是精确相等，写「見込み寸法」就整张表找不到）
                    if (NormalizeKey(row[c]).IndexOf(MitokomiKey, StringComparison.Ordinal) >= 0)
                    {
                        headerRowIndex = r;
                        mitokomiColumn = c;

                        break;
                    }
                }
            }

            if (headerRowIndex < 0)
            {
                return;
            }

            // 「切断公式」列（表头含「切断公式」）：没有这一列时留空（画面上手工填）
            int cutFormulaColumn = -1;
            string[] header = table.Rows[headerRowIndex];

            if (header != null)
            {
                for (int c = 0; c < header.Length; c++)
                {
                    if (NormalizeKey(header[c]).IndexOf(CutFormulaKey, StringComparison.Ordinal) >= 0)
                    {
                        cutFormulaColumn = c;

                        break;
                    }
                }
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            List<MitokomiRow> accepted = new List<MitokomiRow>();
            List<MitokomiRow> rejected = new List<MitokomiRow>();
            string lastCutFormula = string.Empty;

            for (int r = headerRowIndex + 1; r < table.Rows.Count; r++)
            {
                string value = CmdPartAnalyzer.Cell(table.Rows[r], mitokomiColumn);
                string key = NormalizeKey(value);

                // 空行 / 表头重复出现 / 同一見込み 重复（合并单元格）
                if (key.Length == 0 || key == MitokomiKey || !seen.Add(key))
                {
                    continue;
                }

                // 切断公式：合并单元格（只有首行有值、下面几格空）→ 沿用上一个非空值
                string cutFormula = CmdPartAnalyzer.Cell(table.Rows[r], cutFormulaColumn);

                if (cutFormula.Trim().Length > 0)
                {
                    lastCutFormula = cutFormula;
                }
                else if (cutFormulaColumn >= 0)
                {
                    cutFormula = lastCutFormula;
                }

                MitokomiRow item = new MitokomiRow
                {
                    Value = value,
                    CutFormula = cutFormula,
                    Page = page,
                    SourceFile = table.FilePath
                };

                // 見込み 的形态校验：应是「字母 / 汉字 / 假名 + 数字」（NC95 / NC115 …）。
                // 表尾的「計」「備考」「※注記」这类不是見込み —— 收进来会让行数多一条 → 反序配对整体错位
                if (IsMitokomiLike(value))
                {
                    accepted.Add(item);
                }
                else
                {
                    rejected.Add(item);
                }
            }

            if (accepted.Count == 0 && rejected.Count > 0)
            {
                // 形态校验把候选行全排掉了（見込み 的写法出乎意料，例：纯数字）→ 退回不过滤：
                // 宁可交给配对阶段「反序 + 部品名后缀匹配 + 配不上留空」兜底，也不要整张表一条都读不到
                notes.Add(string.Format(
                    "{0}（第 {1} 页）：見込み表 {2} 行都不像見込み（{3}）→ 形态校验退回，全部按見込み 收下",
                    table.Label, page, rejected.Count, JoinValues(rejected)));

                accepted.AddRange(rejected);
            }
            else if (rejected.Count > 0)
            {
                notes.Add(string.Format(
                    "{0}（第 {1} 页）：見込み表排除 {2} 个不像見込み 的格子（{3}）",
                    table.Label, page, rejected.Count, JoinValues(rejected)));
            }

            rows.AddRange(accepted);

            if (accepted.Count > 0)
            {
                notes.Add(string.Format("{0}（第 {1} 页）：見込み表 读取 {2} 行（{3}）", table.Label, page,
                    accepted.Count, cutFormulaColumn >= 0 ? "有「切断公式」列" : "没有「切断公式」列 → 切断公式留空"));
            }
        }

        /// <summary>
        /// 在本页的全部表格里找<b>不带标题的部品表</b>行：
        /// 一行里有一格「以某个見込み 结尾」（例 <c>鴨居NC180</c>）当部品名，
        /// 同一行里还有一格像部品コード（英数字 + 连字符，例 <c>MD-07676</c>）当部品コード。
        /// 找出来的行保持原顺序（从上到下）。
        /// </summary>
        private static List<PartListRow> CollectPartListRows(IList<TableFile> tables, IList<MitokomiRow> mitokomiRows,
            int page, List<string> notes)
        {
            List<PartListRow> rows = new List<PartListRow>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> tableLabels = new HashSet<string>(StringComparer.Ordinal);

            foreach (TableFile table in tables)
            {
                if (table == null || table.Rows == null)
                {
                    continue;
                }

                foreach (string[] row in table.Rows)
                {
                    if (CmdPartAnalyzer.IsEmptyRow(row))
                    {
                        continue;
                    }

                    string partName = string.Empty;
                    string matchedMitokomi = string.Empty;
                    int partNameCell = -1;

                    for (int c = 0; c < row.Length; c++)
                    {
                        string mitokomi;

                        if (!TryMatchPartName(row[c], mitokomiRows, out mitokomi))
                        {
                            continue;
                        }

                        partName = (row[c] ?? string.Empty).Trim();
                        matchedMitokomi = mitokomi;
                        partNameCell = c;

                        break;
                    }

                    if (partNameCell < 0)
                    {
                        continue;
                    }

                    string partCode = string.Empty;

                    // 一行里可能有多个「像部品コード」的格子（例 材質写成 PB12 这种字母+数字）：
                    // 优先取带连字符的（MD-07676 这种部品図番 的写法），都没有连字符时取<b>最后一个</b>
                    // （部品図番 排在部品名 / 材質・規格 之后，靠后的那个才是图番）
                    string firstCandidate = string.Empty;
                    string lastCandidate = string.Empty;
                    string hyphenCandidate = string.Empty;

                    for (int c = 0; c < row.Length; c++)
                    {
                        if (c == partNameCell || !IsPartCodeLike(row[c]))
                        {
                            continue;
                        }

                        string candidate = (row[c] ?? string.Empty).Trim();

                        if (firstCandidate.Length == 0)
                        {
                            firstCandidate = candidate;
                        }

                        lastCandidate = candidate;

                        if (hyphenCandidate.Length == 0 &&
                            candidate.IndexOf('-') >= 0)
                        {
                            hyphenCandidate = candidate;
                        }
                    }

                    partCode = hyphenCandidate.Length > 0 ? hyphenCandidate : lastCandidate;

                    if (firstCandidate.Length > 0 && firstCandidate != partCode)
                    {
                        notes.Add(string.Format(
                            "第 {0} 页：一行里有多个像部品コード 的格子（{1}），取「{2}」（优先带连字符 / 靠后的那个）",
                            page, firstCandidate + " / " + lastCandidate, partCode));
                    }

                    // 没有部品コード 的行不当部品表（避免把备注 / 変更履歴 里提到的部品名 捡进来）
                    if (partCode.Length == 0)
                    {
                        continue;
                    }

                    string key = NormalizeKey(partName) + "#" + NormalizeKey(partCode);

                    if (!seen.Add(key))
                    {
                        continue;
                    }

                    tableLabels.Add(table.Label);

                    rows.Add(new PartListRow
                    {
                        PartName = partName,
                        PartCode = partCode,
                        MitokomiValue = matchedMitokomi,
                        Page = page,
                        SourceFile = table.FilePath
                    });
                }
            }

            if (rows.Count > 0)
            {
                List<string> labels = new List<string>(tableLabels);
                labels.Sort(StringComparer.Ordinal);

                notes.Add(string.Format("{0}（第 {1} 页）：部品表（不带标题）读取 {2} 行",
                    string.Join(" / ", labels.ToArray()), page, rows.Count));
            }

            return rows;
        }

        /// <summary>
        /// 把見込み表 与部品表按<b>反序</b>配对：見込み表第 1 行 ↔ 部品表最后 1 行。
        /// 反序配对到的行如果部品名 末尾不是这个見込み（行数 / 顺序不一致），改按「部品名 末尾 = 見込み」去找；
        /// 还是找不到就把这一行的部品名 / 部品コード 留空（<c>null</c>，不硬套一个对不上的部品）。全程记提示。
        /// </summary>
        private static List<PartListRow> PairRows(IList<MitokomiRow> mitokomiRows, IList<PartListRow> partRows,
            int page, List<string> notes)
        {
            List<PartListRow> reversed = new List<PartListRow>(partRows);
            reversed.Reverse();

            List<PartListRow> paired = new List<PartListRow>(mitokomiRows.Count);

            for (int index = 0; index < mitokomiRows.Count; index++)
            {
                MitokomiRow mitokomi = mitokomiRows[index];
                string want = NormalizeKey(mitokomi.Value);
                PartListRow candidate = index < reversed.Count ? reversed[index] : null;

                if (candidate != null && NormalizeKey(candidate.MitokomiValue) == want)
                {
                    paired.Add(candidate);

                    continue;
                }

                PartListRow fallback = FindPartRowByMitokomi(partRows, want);

                if (fallback != null)
                {
                    notes.Add(string.Format(
                        "第 {0} 页：見込み「{1}」反序配对到「{2}」→ 部品名 末尾不一致，改配「{3}」（{4}）",
                        page, mitokomi.Value, candidate == null ? "（无）" : candidate.PartName,
                        fallback.PartName, fallback.PartCode));
                    paired.Add(fallback);

                    continue;
                }

                notes.Add(string.Format(
                    "第 {0} 页：見込み「{1}」{2}",
                    page, mitokomi.Value, candidate == null
                        ? "部品表里没有可配对的行 → 部品名 / 部品コード 留空"
                        : "反序配对到的「" + candidate.PartName + "」部品名 末尾不一致，且部品表里没有末尾 = 这个見込み 的行 → 部品名 / 部品コード 留空"));
                paired.Add(null);
            }

            return paired;
        }

        /// <summary>在部品表行里找「部品名 末尾 = 这个見込み」的那一行（找不到返回 <c>null</c>）。</summary>
        private static PartListRow FindPartRowByMitokomi(IList<PartListRow> partRows, string mitokomiKey)
        {
            foreach (PartListRow row in partRows)
            {
                if (row != null && NormalizeKey(row.MitokomiValue) == mitokomiKey)
                {
                    return row;
                }
            }

            return null;
        }

        /// <summary>
        /// 这一格是不是「部品名（末尾 = 見込み）」：归一化后以某个見込み 结尾、且前面还有字符
        /// （<c>鴨居NC180</c> 算；<c>NC180</c> 本身不算 —— 見込み表 自己那一格就是 <c>NC180</c>；
        /// <c>TJ-3086 NC140追加</c> / <c>H310C10004</c> 这种不以見込み 结尾的也不算）。
        /// 多个見込み 都能当后缀时取最长的那个。
        /// </summary>
        private static bool TryMatchPartName(string cell, IList<MitokomiRow> mitokomiRows, out string matched)
        {
            matched = string.Empty;

            string key = NormalizeKey(cell);

            if (key.Length == 0)
            {
                return false;
            }

            string bestKey = string.Empty;

            foreach (MitokomiRow row in mitokomiRows)
            {
                if (row == null)
                {
                    continue;
                }

                string suffix = NormalizeKey(row.Value);

                if (suffix.Length == 0 || key.Length <= suffix.Length ||
                    !key.EndsWith(suffix, StringComparison.Ordinal))
                {
                    continue;
                }

                if (suffix.Length > bestKey.Length)
                {
                    bestKey = suffix;
                    matched = row.Value;
                }
            }

            return matched.Length > 0;
        }

        /// <summary>
        /// 这一格像不像部品コード：全是半角英数字 / 连字符（<c>-</c>）、字母与数字都有、长度
        /// <see cref="MinPartCodeLength"/>～<see cref="MaxPartCodeLength"/>（<c>MD-07676</c> 算；
        /// <c>MDF+HPJシート</c> / <c>24/10/31</c> 不算）。
        /// </summary>
        private static bool IsPartCodeLike(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            string text = value.Trim();

            if (text.Length < MinPartCodeLength || text.Length > MaxPartCodeLength)
            {
                return false;
            }

            bool hasLetter = false;
            bool hasDigit = false;

            foreach (char c in text)
            {
                if (c >= '0' && c <= '9')
                {
                    hasDigit = true;
                }
                else if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))
                {
                    hasLetter = true;
                }
                else if (c != '-')
                {
                    return false;
                }
            }

            return hasLetter && hasDigit;
        }

        /// <summary>
        /// 这一格像不像「見込み」的值：含至少一个数字 + 至少一个非数字（字母 / 汉字 / 假名），
        /// 不含空白，长度 2～20（<c>NC95</c> / <c>NC115</c> / <c>枠NC180</c> 算；
        /// <c>計</c> / <c>備考</c> / <c>※注記</c> / <c>95</c>（纯数字）/ <c>1</c> 不算）。
        /// </summary>
        private static bool IsMitokomiLike(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            string text = value.Trim();

            if (text.Length < 2 || text.Length > 20)
            {
                return false;
            }

            bool hasDigit = false;
            bool hasOther = false;

            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c))
                {
                    return false;
                }

                if (c >= '0' && c <= '9')
                {
                    hasDigit = true;
                }
                else
                {
                    hasOther = true;
                }
            }

            return hasDigit && hasOther;
        }

        /// <summary>日志里把被排除的見込み 候选拼成一行（<c>計 / 備考 / ※注記</c>）。</summary>
        private static string JoinValues(IList<MitokomiRow> rows)
        {
            List<string> values = new List<string>();

            foreach (MitokomiRow row in rows)
            {
                if (row != null && !string.IsNullOrWhiteSpace(row.Value))
                {
                    values.Add("「" + row.Value.Trim() + "」");
                }
            }

            return string.Join(" / ", values.ToArray());
        }

        /// <summary>
        /// 比较用的归一化：去空白 / 换行（<see cref="CmdPartAnalyzer.Normalize"/>）→ 全角英数字转半角 → 转大写。
        /// 表头 / 見込み / 部品名 可能写成全角（<c>ＮＣ９５</c>）或小写，统一后比较。
        /// </summary>
        private static string NormalizeKey(string value)
        {
            string text = CmdPartAnalyzer.Normalize(value);

            if (text.Length == 0)
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder(text.Length);

            foreach (char c in text)
            {
                char ch = c;

                if (ch >= '\uFF01' && ch <= '\uFF5E')
                {
                    ch = (char)(ch - 0xFEE0);
                }

                builder.Append(char.ToUpperInvariant(ch));
            }

            return builder.ToString();
        }
    }
}
