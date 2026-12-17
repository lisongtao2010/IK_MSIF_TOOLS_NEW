using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace MSIFAITOOLS.Services
{
    /// <summary>
    /// <c>classify\特注品.json</c> 里的一条明细 = Excel 部品表（「カメラ」表）的一行：
    /// 品種 / 部品名 / 枠区分 / 部品コード / 追加対応特注寸法，另带来源（file / sheet / row）。
    /// 结构与 <c>CadPartSplitter</c> 的 <c>TzJsonBuilder</c> 写出的一致（见 docs\分割原理.md 3.15）。
    /// </summary>
    internal sealed class CmdTzEntry
    {
        /// <summary>品種（与装配图的「品種」比对的词）。</summary>
        public string Variety { get; set; }

        /// <summary>部品名。</summary>
        public string PartName { get; set; }

        /// <summary>枠区分。</summary>
        public string FrameKind { get; set; }

        /// <summary>部品コード。</summary>
        public string PartCode { get; set; }

        /// <summary>追加対応特注寸法。</summary>
        public string SpecialSize { get; set; }

        /// <summary>
        /// 開発番号（Excel 部品表の「開発番号」列。例：<c>I400/I402</c> / <c>H310</c>）。
        /// 1 格に <c>I400/I402</c> のように 2 つ書かれていることがあり、そのときは 2 つの開発番号
        /// （<c>/</c> 区切り）。空 = この明細には開発番号がない（そのときは従来どおり「品種」で突き合わせる）。
        /// </summary>
        public string DevelopmentNumber { get; set; }

        /// <summary>
        /// 員数（= 部品基本信息表的「数量」）。Excel 部品表 / 特注品.csv / 特注品.json 里没有时为空，
        /// 写库时照原样写进「数量」列（「特注 = 1」的行不会被清空）。
        /// </summary>
        public string Quantity { get; set; }

        /// <summary>来源 Excel 文件名。</summary>
        public string FileName { get; set; }

        /// <summary>来源表名（正常是 カメラ）。</summary>
        public string Sheet { get; set; }

        /// <summary>来源 Excel 的行号（1 起，回溯用）。</summary>
        public int Row { get; set; }

        /// <summary>
        /// 来源文件：读 <c>classify\特注品.json</c> 时为空（调用方另给路径），
        /// 读 <c>特注品.csv</c> 时是该 CSV 的完整路径（写进「来源表格文件」）。
        /// </summary>
        public string SourcePath { get; set; }
    }

    /// <summary>
    /// 一次「特注品.json 部品追加」的结果：命中的部品明细 + 统计 + 提示。
    /// 由 <see cref="CmdTzPartCollector.Collect"/> 生成，供【CMD 分析】写库。
    /// </summary>
    internal sealed class CmdTzPartResult
    {
        public CmdTzPartResult(string drawingNo)
        {
            DrawingNo = drawingNo ?? string.Empty;
            Parts = new List<PartBasicInfo>();
            Notes = new List<string>();
            MatchedKindTexts = new List<string>();
            MatchedDevelopmentNumbers = new List<string>();
        }

        /// <summary>アッセンブリ図 の 図番（= 这些部品挂到的図番）。</summary>
        public string DrawingNo { get; private set; }

        /// <summary>命中品種的部品明细（尚未入库）。</summary>
        public List<PartBasicInfo> Parts { get; private set; }

        /// <summary>处理过程中的提示（由调用方写进日志）。</summary>
        public List<string> Notes { get; private set; }

        /// <summary>命中的品種原文（去重，日志用）。</summary>
        public List<string> MatchedKindTexts { get; private set; }

        /// <summary>命中的開発番号原文（去重，日志用）。</summary>
        public List<string> MatchedDevelopmentNumbers { get; private set; }

        /// <summary>明细条数（<c>特注品.csv</c> / <c>特注品.json</c> 读到的行数）。</summary>
        public int EntryCount { get; set; }

        /// <summary>命中装配图「品種」（老清单为「分类依据」）或 開発番号 的明细条数。</summary>
        public int MatchedEntryCount { get; set; }

        /// <summary>按「開発番号 与 PDF 名（図番）先头一致」命中的明细条数。</summary>
        public int DevelopmentMatchedCount { get; set; }

        /// <summary>品種为空（不知道属于哪个品種）而跳过的条数。</summary>
        public int BlankKindCount { get; set; }

        /// <summary>部品コード 无效（空 / 占位符 / 不含英文字母）而跳过的条数。</summary>
        public int InvalidCodeRowCount { get; set; }

        /// <summary>明细里带「追加不要」这类字样（Excel 明说不要追加）而跳过的条数。</summary>
        public int NoNeedRowCount { get; set; }

        /// <summary>同一「品種 + 部品名 + 部品コード + 枠区分」全部相同而跳过的条数。</summary>
        public int SkippedRowCount { get; set; }
    }

    /// <summary>
    /// 【CMD 分析】第 4 步的追加逻辑（步骤名见 <c>CmdAnalysisSteps.TzAppendStep</c>：
    /// 「特注品.json 部品追加」）：明细带<b>開発番号</b>（Excel 部品表的「開発番号」列，
    /// 如 <c>I400/I402</c>）时按 <b>開発番号 ↔ アッセンブリ図 PDF 名（先頭一致）</b>，
    /// 不带時按明细の「品種」属于アッセンブリ図 的<b>品種</b>
    /// （清单「品種」列原文；老清单没有这一列时退回「分类依据」列）判定命中后，
    /// 登记到部品基本信息表（<b>不调用 AI</b>、不写任何文件）。
    /// <para>
    /// <b>明细从哪来</b>：优先读最前面那步生成的 <c>AiAppData\&lt;文件名&gt;\特注品.csv</c>
    /// （<see cref="LoadCsvEntries"/>，<b>不再解析 Excel</b>）；一个 CSV 都没有时才退回读
    /// <c>classify\特注品.json</c>（<see cref="LoadEntries"/>，旧名 <c>tz.json</c> 的文件不再读）。
    /// </para>
    ///
    /// 流程：
    /// <list type="number">
    ///   <item>读 <c>&lt;输出根目录&gt;\classify\PdfInfoList.txt</c>（図番号 / 文件名 / 图面分类 / 品種 / 分类依据），
    ///         取出「图面分类 = アッセンブリ図」的记录的<b>品種</b>（形如
    ///         <c>H310 １７ラシッサ 片引戸 枠</c>；老清单没有「品種」列时退回「分类依据」列的
    ///         <c>table_05.csv：H310 １７ラシッサ 片引戸 枠 アッセンブリ図</c>）；</item>
    ///   <item>读明细：<c>&lt;输出根目录&gt;\&lt;文件名&gt;\特注品.csv</c>（表头 品種 / 部品名 / 枠区分 /
    ///         部品コード / 員数 / 追加対応特注寸法 / 開発番号）；一个 CSV 都没有时退回 <c>classify\特注品.json</c>
    ///         （顶层 <c>items</c> 数组，字段相同）；</item>
    ///   <item>明细带 <b>開発番号</b> 时用 <see cref="DevelopmentNumberMatches"/> 判定：開発番号 が
    ///         アッセンブリ図 PDF 名（<c>図番</c>）の先頭と一致すれば命中
    ///         （<c>I400</c> → <c>I400U10004…pdf</c>）；<c>I400/I402</c> のように <c>/</c> 区切りで
    ///         2 つ書かれているときは<b>どちらかと一致</b>すれば命中（= 2 つの開発番号）——
    ///         このとき明细の「品種」は見ない（開発番号 が優先）。</item>
    ///   <item>明细不带 開発番号 时，品種判定用 <see cref="CmdKindMatcher"/>（与第 3 步「要領図部品追加」完全同一套）：
    ///         <b>品種原文里出现过的品種都算命中</b> —— 原文形如
    ///         <c>H310 １７ラシッサ V引違戸2枚建枠 Wモーション アッセンブリ図</c> 时一起命中
    ///         「V引違戸2枚建」「引違戸2枚建」「引違戸2枚建枠」；<c>H310 V片引戸/2/3枚建/V引分戸枠</c>
    ///         会先按 <c>/</c> 切开，再把「V片引戸」与「2」「3枚建」组合回「V片引戸2枚建」「V片引戸3枚建」。
    ///         唯一的例外是<b>后面紧跟数字的泛称</b>：原文里有「片引戸2枚建」时「片引戸」不算命中；</item>
    ///   <item>命中的条目转成 <see cref="PartBasicInfo"/>：図番 = アッセンブリ図 の図番、页码 = 1，
    ///         部品名 / 枠区分 / 部品コード 取明细（<c>特注品.csv</c> / <c>特注品.json</c>）的同名列，
    ///         追加対応特注寸法进备注
    ///         （<c>品種：片引戸；特注寸法：2199 ≦Ｗ</c>）、<b>特注 = <see cref="SpecialNoteMark"/></b>（<c>1</c>），
    ///         校验状态 = 未校验；</item>
    ///   <item>追加対応特注寸法由 <see cref="ApplySpecialSize"/> 解析成 H / W 范围：
    ///         <c>2199 ≦Ｗ</c> → W下限 = 2199、W上限 = 9999；<c>Ｗ ≦ 2199</c> → W下限 = 空、
    ///         W上限 = 2199（只写上限时下限<b>留空</b>，不补 0）；</item>
    ///   <item>明细里带「追加不要」这类字样（品種 / 部品名 / 枠区分 / 部品コード / 追加対応特注寸法 任一处，
    ///         见 <see cref="NoNeedMarks"/>）→ <b>整条不追加</b>；</item>
    ///   <item>部品コード 必须是含英文字母的编码（空 / 占位符 / 纯数字一律丢弃），
    ///         同一「品種 + 部品名 + 部品コード + 枠区分」只登录一条
    ///         （枠区分 不同 = 另一条明细，如 上枠セット / 縦枠セット 各一条）；</item>
    ///   <item>番号由调用方给起始值后连续编号（唯一索引是 図番 + 页码 + 番号 + 部品コード）。</item>
    /// </list>
    /// </summary>
    internal sealed class CmdTzPartCollector
    {
        /// <summary>
        /// Excel 部品表文件名（放在 <c>classify</c> 目录下，与 <c>PdfInfoList.txt</c> 同级）。
        /// 旧名是 <c>tz.json</c>（升级前的旧文件不再读，重跑一次分解即可重新生成）。
        /// </summary>
        public const string FileName = "特注品.json";

        /// <summary>分类清单目录名。</summary>
        public const string ClassifyFolderName = "classify";

        /// <summary>分类清单文件名。</summary>
        public const string PdfInfoListFileName = "PdfInfoList.txt";

        /// <summary>备注里「品種」的前缀（与第 3 步一致）。</summary>
        public const string RemarkKindPrefix = "品種：";

        /// <summary>备注里「特注寸法」的前缀（追加対応特注寸法）。</summary>
        public const string RemarkSpecialSizePrefix = "特注寸法：";

        /// <summary>
        /// 「特注」列的值：特注品.json 的明细都是「追加対応」部品，一律标 <c>1</c>
        /// （特注寸法原文留在备注里对照，见 <see cref="RemarkSpecialSizePrefix"/>）。
        /// 与 <see cref="PartBasicInfo.SpecialNoteMark"/> 同值（写库前按它决定是否清空数量 / 切断寸法）。
        /// </summary>
        public const string SpecialNoteMark = PartBasicInfo.SpecialNoteMark;

        /// <summary>
        /// 明细里出现这些字样（写在 品種 / 部品名 / 枠区分 / 部品コード / 追加対応特注寸法 任一处）
        /// 就表示这张 Excel 明确说不要追加，整条跳过（判定忽略全角 / 空白 / 大小写）。
        /// </summary>
        private static readonly string[] NoNeedMarks = new string[]
        {
            "追加不要", "追加しない", "追加なし", "追加無し"
        };

        /// <summary>
        /// 特注寸法只写下限时的上限固定值（<c>2199 ≦Ｗ</c> → W下限 2199、W上限 9999）。
        /// 只写上限时下限不补值 —— 留空（<c>Ｗ ≦ 2199</c> → W下限 空、W上限 2199）。
        /// </summary>
        public const int SpecialSizeOpenUpper = 9999;

        /// <summary>特注品.json 顶层存放明细的键。</summary>
        private const string ItemKey = "items";

        private const string VarietyKey = "品種";
        private const string PartNameKey = "部品名";
        private const string FrameKindKey = "枠区分";
        private const string PartCodeKey = "部品コード";
        private const string SpecialSizeKey = "追加対応特注寸法";

        /// <summary>
        /// 「員数」= 部品基本信息表的「数量」。Excel 部品表 / 特注品.csv 里有就带上，
        /// 【AI 分析】的特注品数量设定也会写进 特注品.json
        /// （见 <see cref="SpecialProductQuantityAdvisor"/>），第 4 步一并写进「数量」列。
        /// </summary>
        private const string QuantityKey = "員数";

        /// <summary>
        /// 開発番号（Excel 部品表の「開発番号」列）。アッセンブリ図 PDF 名の先頭と一致する
        /// （<c>I400</c> → <c>I400U10004…pdf</c>）。<c>I400/I402</c> のように 2 つ書かれていることがある。
        /// </summary>
        private const string DevelopmentNumberKey = "開発番号";

        private const string FileKey = "file";
        private const string SheetKey = "sheet";
        private const string RowKey = "row";

        /// <summary>PdfInfoList.txt 的列名。</summary>
        private const string HeaderDrawingNo = "図番号";

        private const string HeaderCategory = "图面分类";

        /// <summary>
        /// 「品種」的列名（与第 3 步读 <c>02_要領図_部品機能情報.csv</c> 用的是同一个列名）：
        /// 装配图的品種以这一列为准。
        /// </summary>
        private const string HeaderKind = "品種";

        /// <summary>「分类依据」的列名：只有老清单（升级前）没有「品種」列时才退回用它。</summary>
        private const string HeaderEvidence = "分类依据";

        /// <summary><c>&lt;输出根目录&gt;\classify</c>。</summary>
        public static string GetClassifyDirectory(string outputDirectory)
        {
            return Path.Combine(outputDirectory ?? string.Empty, ClassifyFolderName);
        }

        /// <summary><c>&lt;输出根目录&gt;\classify\特注品.json</c>。</summary>
        public static string GetFilePath(string outputDirectory)
        {
            return Path.Combine(GetClassifyDirectory(outputDirectory), FileName);
        }

        /// <summary><c>&lt;输出根目录&gt;\classify\PdfInfoList.txt</c>。</summary>
        public static string GetPdfInfoListPath(string outputDirectory)
        {
            return Path.Combine(GetClassifyDirectory(outputDirectory), PdfInfoListFileName);
        }

        /// <summary>
        /// 读 <c>classify\PdfInfoList.txt</c>，返回「图面分类 = アッセンブリ図」的
        /// 図番 → <b>品種</b>原文（清单「品種」列；<b>以该列为准</b>：这一格为空就是没有品種，
        /// 不再退回「分类依据」；只有老清单连「品種」列都没有时才退回「分类依据」列原文）。
        /// 读不到文件 / 表头不对时记一条 <paramref name="notes"/> 并返回空表
        /// （调用方随后退回用一览的 <see cref="PdfClassification.Kind"/>）。
        /// </summary>
        public static Dictionary<string, string> ReadAssemblyKindTexts(string outputDirectory,
            IList<string> notes)
        {
            Dictionary<string, string> kindTexts =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string path = GetPdfInfoListPath(outputDirectory);

            if (!File.Exists(path))
            {
                AddNote(notes, string.Format("找不到 {0}（{1}）：改用一览里的品種",
                    PdfInfoListFileName, GetClassifyDirectory(outputDirectory)));

                return kindTexts;
            }

            List<string[]> rows;

            try
            {
                rows = ReadCsv(path);
            }
            catch (Exception ex)
            {
                AddNote(notes, string.Format("{0}：读取失败（{1}：{2}）", PdfInfoListFileName,
                    ex.GetType().Name, ex.Message));

                return kindTexts;
            }

            if (rows.Count == 0)
            {
                AddNote(notes, PdfInfoListFileName + "：文件为空");
                return kindTexts;
            }

            string[] header = rows[0];
            int drawingNoCol = IndexOfHeader(header, HeaderDrawingNo);
            int categoryCol = IndexOfHeader(header, HeaderCategory);

            if (drawingNoCol < 0 || categoryCol < 0)
            {
                AddNote(notes, string.Format("{0}：表头没有「{1} / {2}」列（表头：{3}）",
                    PdfInfoListFileName, HeaderDrawingNo, HeaderCategory, JoinHeader(header)));

                return kindTexts;
            }

            int kindCol = IndexOfHeader(header, HeaderKind);
            bool usingEvidenceColumn = false;

            if (kindCol < 0)
            {
                // 升级前的老清单只有「分类依据」列：退回用它（与改动前的行为一致）
                AddNote(notes, string.Format("{0}：表头没有「{1}」列 → 退回「{2}」列",
                    PdfInfoListFileName, HeaderKind, HeaderEvidence));

                kindCol = IndexOfHeader(header, HeaderEvidence);
                usingEvidenceColumn = true;
            }

            if (kindCol < 0)
            {
                AddNote(notes, string.Format("{0}：表头没有「{1} / {2}」列（表头：{3}）",
                    PdfInfoListFileName, HeaderKind, HeaderEvidence, JoinHeader(header)));

                return kindTexts;
            }

            int blankKindCount = 0;

            for (int rowIndex = 1; rowIndex < rows.Count; rowIndex++)
            {
                string[] row = rows[rowIndex];

                if (IsEmptyRow(row))
                {
                    continue;
                }

                if (PdfCategoryNames.Parse(Cell(row, categoryCol)) != PdfCategory.Assembly)
                {
                    continue;
                }

                string drawingNo = CleanDrawingNo(Cell(row, drawingNoCol));

                if (drawingNo.Length == 0 || kindTexts.ContainsKey(drawingNo))
                {
                    continue;
                }

                // 有「品種」列时这一格为空 = 该图没有品種（不退回「分类依据」，见上面说明）
                string kindText = Cell(row, kindCol).Trim();

                if (kindText.Length == 0)
                {
                    blankKindCount++;
                }

                kindTexts.Add(drawingNo, kindText);
            }

            if (blankKindCount > 0)
            {
                AddNote(notes, string.Format(
                    "{0}：「{1}」列为空的アッセンブリ図 {2} 个（这些图没有品種 → 只登录共通部品 / 跳过特注品追加）",
                    PdfInfoListFileName, usingEvidenceColumn ? HeaderEvidence : HeaderKind, blankKindCount));
            }

            return kindTexts;
        }

        /// <summary>
        /// 读 <c>classify\特注品.json</c>，返回全部明细（顺序与文件一致）。
        /// 文件缺失 / 解析失败时记一条 <paramref name="notes"/> 并返回空表。
        /// 顶层结构：<c>{ "item_count": N, "items": [ { "品種": …, "部品名": … }, … ] }</c>。
        /// </summary>
        public static List<CmdTzEntry> LoadEntries(string outputDirectory, IList<string> notes)
        {
            List<CmdTzEntry> entries = new List<CmdTzEntry>();
            string path = GetFilePath(outputDirectory);

            if (!File.Exists(path))
            {
                AddNote(notes, string.Format("找不到 {0}（先跑【开始分解】生成 Excel 部品表）：跳过 特注品.json 部品",
                    Path.Combine(ClassifyFolderName, FileName)));

                return entries;
            }

            string text;

            try
            {
                text = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                AddNote(notes, string.Format("{0}：读取失败（{1}：{2}）", FileName,
                    ex.GetType().Name, ex.Message));

                return entries;
            }

            if (text.Trim().Length == 0)
            {
                AddNote(notes, FileName + "：文件为空");

                return entries;
            }

            object root;

            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = int.MaxValue;
                root = serializer.DeserializeObject(text);
            }
            catch (Exception ex)
            {
                AddNote(notes, string.Format("{0}：解析失败（{1}：{2}）", FileName,
                    ex.GetType().Name, ex.Message));

                return entries;
            }

            Dictionary<string, object> map = root as Dictionary<string, object>;
            object itemsValue = null;

            if (map == null || !map.TryGetValue(ItemKey, out itemsValue))
            {
                AddNote(notes, string.Format("{0}：没有「{1}」数组", FileName, ItemKey));

                return entries;
            }

            object[] items = itemsValue as object[];

            if (items == null)
            {
                AddNote(notes, string.Format("{0}：「{1}」不是数组", FileName, ItemKey));

                return entries;
            }

            foreach (object item in items)
            {
                Dictionary<string, object> row = item as Dictionary<string, object>;

                if (row == null)
                {
                    continue;
                }

                CmdTzEntry entry = new CmdTzEntry();
                entry.Variety = GetText(row, VarietyKey);
                entry.PartName = GetText(row, PartNameKey);
                entry.FrameKind = GetText(row, FrameKindKey);
                entry.PartCode = GetText(row, PartCodeKey);
                entry.SpecialSize = GetText(row, SpecialSizeKey);
                entry.Quantity = GetText(row, QuantityKey);
                entry.DevelopmentNumber = GetText(row, DevelopmentNumberKey);
                entry.FileName = GetText(row, FileKey);
                entry.Sheet = GetText(row, SheetKey);
                entry.Row = GetInt(row, RowKey);
                entries.Add(entry);
            }

            return entries;
        }

        /// <summary>
        /// 读【CMD 分析】最前面那一步（<see cref="CmdSpecialProductCsvExporter"/>）写出的所有
        /// <c>特注品.csv</c>（<c>&lt;outputDirectory&gt;\&lt;文件名&gt;\特注品.csv</c>），
        /// 转成与 <c>特注品.json</c> 相同的明细列表 —— 第 4 步<b>直接用它，不再解析 Excel</b>。
        /// <para>
        /// 列按表头名找：品種 / 部品名 / 枠区分 / 部品コード / 追加対応特注寸法 / 員数
        /// （表头里没有的列按空处理；「員数」→ 部品基本信息表的「数量」）。
        /// 一个 CSV 都没有时记一条 <paramref name="notes"/>，调用方可以退回读 <c>特注品.json</c>。
        /// </para>
        /// </summary>
        /// <param name="outputDirectory"><c>&lt;PDF 文件夹&gt;\AiAppData</c>（CSV 就写在各子文件夹里）。</param>
        /// <param name="notes">提示（由调用方写进日志）。</param>
        /// <param name="fileCount">读到明细的 CSV 个数。</param>
        public static List<CmdTzEntry> LoadCsvEntries(string outputDirectory, IList<string> notes,
            out int fileCount)
        {
            fileCount = 0;

            List<CmdTzEntry> entries = new List<CmdTzEntry>();
            List<string> paths = FindSpecialProductCsvFiles(outputDirectory);

            if (paths.Count == 0)
            {
                AddNote(notes, string.Format("找不到 {0}（先跑最前面的「{1}」）：跳过 {2} 部品",
                    CmdSpecialProductCsvExporter.CsvFileName, CmdAnalysisSteps.SpecialProductCsvName,
                    FileName));

                return entries;
            }

            foreach (string path in paths)
            {
                List<string[]> rows;

                try
                {
                    rows = ReadCsv(path);
                }
                catch (Exception ex)
                {
                    AddNote(notes, string.Format("{0}：读取失败（{1}：{2}）", Path.GetFileName(path),
                        ex.GetType().Name, ex.Message));

                    continue;
                }

                if (rows.Count == 0)
                {
                    continue;
                }

                string[] header = rows[0];
                int kindCol = IndexOfHeader(header, VarietyKey);
                int nameCol = IndexOfHeader(header, PartNameKey);
                int frameCol = IndexOfHeader(header, FrameKindKey);
                int codeCol = IndexOfHeader(header, PartCodeKey);
                int sizeCol = IndexOfHeader(header, SpecialSizeKey);
                int quantityCol = IndexOfHeader(header, QuantityKey);
                int developmentCol = IndexOfHeader(header, DevelopmentNumberKey);

                if (kindCol < 0)
                {
                    AddNote(notes, string.Format("{0}：表头没有「{1}」列（表头：{2}），跳过",
                        Path.GetFileName(path), VarietyKey, JoinHeader(header)));

                    continue;
                }

                // 「文件名」= 该 CSV 所在的文件夹名（= 特注品 xlsx / 図番，例 H310Z10004）
                string fileName = Path.GetFileName(Path.GetDirectoryName(path));

                for (int rowIndex = 1; rowIndex < rows.Count; rowIndex++)
                {
                    string[] row = rows[rowIndex];

                    if (IsEmptyRow(row))
                    {
                        continue;
                    }

                    CmdTzEntry entry = new CmdTzEntry();
                    entry.Variety = Cell(row, kindCol);
                    entry.PartName = nameCol < 0 ? string.Empty : Cell(row, nameCol);
                    entry.FrameKind = frameCol < 0 ? string.Empty : Cell(row, frameCol);
                    entry.PartCode = codeCol < 0 ? string.Empty : Cell(row, codeCol);
                    entry.SpecialSize = sizeCol < 0 ? string.Empty : Cell(row, sizeCol);
                    entry.Quantity = quantityCol < 0 ? string.Empty : Cell(row, quantityCol);
                    entry.DevelopmentNumber = developmentCol < 0 ? string.Empty : Cell(row, developmentCol);
                    entry.FileName = fileName;
                    entry.Sheet = CmdSpecialProductCsvExporter.PartSheetName;
                    entry.Row = rowIndex + 1;
                    entry.SourcePath = path;
                    entries.Add(entry);
                }

                fileCount++;
            }

            return entries;
        }

        /// <summary>
        /// 递归找 <c>&lt;outputDirectory&gt;</c> 下的所有 <c>特注品.csv</c>（按路径排序，结果稳定）。
        /// 目录不存在 / 读不了时返回空表（调用方会记一条「找不到 特注品.csv」）。
        /// </summary>
        private static List<string> FindSpecialProductCsvFiles(string outputDirectory)
        {
            List<string> paths = new List<string>();

            if (string.IsNullOrWhiteSpace(outputDirectory) || !Directory.Exists(outputDirectory))
            {
                return paths;
            }

            try
            {
                string[] files = Directory.GetFiles(outputDirectory,
                    CmdSpecialProductCsvExporter.CsvFileName, SearchOption.AllDirectories);

                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                paths.AddRange(files);
            }
            catch (Exception)
            {
                // 目录读不了当作没有
            }

            return paths;
        }

        /// <summary>
        /// 把明细（<c>特注品.json</c> 或 <c>特注品.csv</c>）里命中该装配图的转成部品基本信息（不写库）。
        /// <para>
        /// <b>命中判定</b>：
        /// <list type="bullet">
        ///   <item>明细带<b>開発番号</b>（Excel 部品表的「開発番号」列，如 <c>I400/I402</c>）时：
        ///         用開発番号 去匹配<b>アッセンブリ図 的 PDF 名</b>（<c>図番</c>）—— PDF 名の先頭が
        ///         開発番号 と一致すれば命中（<c>I400</c> → <c>I400U10004…pdf</c>）。
        ///         <c>I400/I402</c> のように <c>/</c> 区切りで 2 つ書かれているときは
        ///         <b>どちらかと一致</b>すれば命中（= 2 つの開発番号）。</item>
        ///   <item>明细不带開発番号 时：従来どおり、明细の「品種」∈ 装配图的品種
        ///         （<see cref="CmdKindMatcher"/>，与第 3 步 要領図部品 同一套规则）。</item>
        /// </list>
        /// </para>
        /// </summary>
        /// <param name="drawingNo">アッセンブリ図 の図番（PDF 名の拡張子なし；这些部品挂到它名下）。</param>
        /// <param name="assemblyKindText">
        /// 该図番的<b>品種</b>原文（来自 <c>PdfInfoList.txt</c> 的「品種」列；
        /// 老清单没有这一列时是「分类依据」列原文，与 <see cref="PdfClassification.Kind"/> 同源）。
        /// 空 = 该图没有品種（開発番号 匹配不受影响）。
        /// </param>
        /// <param name="sourcePath">
        /// 兜底用的「来源表格文件」路径：明细自带 <see cref="CmdTzEntry.SourcePath"/>（= 读的是
        /// <c>特注品.csv</c>）时以明细为准，只有读 <c>特注品.json</c> 时才用它。
        /// </param>
        /// <param name="pdfFile">该アッセンブリ図 的 PDF 路径（写进「来源PDF」，可为空）。</param>
        /// <param name="entries">已经读好的明细（<c>特注品.csv</c> 或 <c>特注品.json</c>）。</param>
        /// <param name="startNumber">本次追加行的起始「番号」（接在已有行之后）。</param>
        public CmdTzPartResult Collect(string drawingNo, string assemblyKindText, string sourcePath,
            string pdfFile, IList<CmdTzEntry> entries, int startNumber)
        {
            CmdTzPartResult result = new CmdTzPartResult(drawingNo);

            if (entries == null || entries.Count == 0)
            {
                return result;
            }

            result.EntryCount = entries.Count;

            // 提示里的来源名：读 特注品.csv 时写 CSV，读 特注品.json 时写 特注品.json
            string sourceName = GetEntrySourceName(entries);

            string matchText = assemblyKindText ?? string.Empty;

            // 先看这次明细里有哪些品種（非空）
            List<string> kindTexts = new List<string>();
            HashSet<string> kindKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (CmdTzEntry entry in entries)
            {
                if (entry == null)
                {
                    continue;
                }

                string key = NormalizeKey(entry.Variety);

                if (IsBlankKind(key) || kindKeys.Contains(key))
                {
                    continue;
                }

                kindKeys.Add(key);
                kindTexts.Add(entry.Variety.Trim());
            }

            // 品種比对交给公共实现 <see cref="CmdKindMatcher"/>（与第 3 步 要領図部品 同一套规则）：
            // 品種原文里出现过的品種都算命中（V 前缀 / 枠 后缀可省略、跨分隔符 / 数量组合也能命中），
            // 只有「后面紧跟数字的泛称」（片引戸 と 片引戸2枚建）不算
            HashSet<string> matchedKinds = CmdKindMatcher.ResolveMatchedKinds(kindKeys, matchText);

            // 日志措辞用：品種原文里一个「整词完全一致」的品種都没有 = 全靠包含比较命中
            bool useContains = !CmdKindMatcher.AnyExactTokenHit(kindKeys, matchText);

            // 这次明细里有哪些開発番号（非空，日志用）
            List<string> developmentTexts = new List<string>();

            foreach (CmdTzEntry entry in entries)
            {
                if (entry == null)
                {
                    continue;
                }

                if (SplitDevelopmentNumbers(entry.DevelopmentNumber).Count > 0)
                {
                    AddKindText(developmentTexts, entry.DevelopmentNumber);
                }
            }

            HashSet<string> addedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (CmdTzEntry entry in entries)
            {
                if (entry == null)
                {
                    continue;
                }

                string kindKey = NormalizeKey(entry.Variety);
                bool blankKind = IsBlankKind(kindKey);

                // 開発番号 がある明细は PDF 名（図番）の先頭一致で判定する（品種 は見ない）。
                // 開発番号 がない明细は従来どおり 品種 で判定する。
                bool hasDevelopment = SplitDevelopmentNumbers(entry.DevelopmentNumber).Count > 0;
                bool developmentMatched = hasDevelopment &&
                    DevelopmentNumberMatches(entry.DevelopmentNumber, drawingNo);
                bool matched = hasDevelopment ? developmentMatched : matchedKinds.Contains(kindKey);

                if (!matched)
                {
                    // 品種も開発番号も持たない明细 = 品種为空（開発番号がある場合は上の判定に乗る）
                    if (!hasDevelopment && blankKind)
                    {
                        result.BlankKindCount++;
                    }

                    continue;
                }

                result.MatchedEntryCount++;

                if (hasDevelopment)
                {
                    // 開発番号 で命中した明细は「命中品種」には入れない（何で命中したかを分けて出す）
                    result.DevelopmentMatchedCount++;
                    AddKindText(result.MatchedDevelopmentNumbers, entry.DevelopmentNumber);
                }
                else if (!blankKind)
                {
                    AddKindText(result.MatchedKindTexts, entry.Variety);
                }

                // Excel 上明写「追加不要」这类字样：不追加到部品基本信息
                if (IsNoNeedEntry(entry))
                {
                    result.NoNeedRowCount++;

                    continue;
                }

                if (!IsValidPartCode(entry.PartCode))
                {
                    result.InvalidCodeRowCount++;

                    continue;
                }

                // 同一 図番 里 同品種 / 同部品 / 同コード / 同区分 只取一次。
                // 枠区分 必须进键：同一个部品コード 会同时用在不同的区分上
                //（例：LAVS639「ロットＮｏ．ラベル」在 上枠セット / 縦枠セット 各 1 条），
                // 少了区分，第二条会被当成重复丢掉
                string dedupeKey = kindKey + "#" + NormalizeKey(entry.PartName) + "#" +
                    NormalizeKey(entry.PartCode) + "#" + NormalizeKey(entry.FrameKind);

                if (!addedKeys.Add(dedupeKey))
                {
                    result.SkippedRowCount++;

                    continue;
                }

                PartBasicInfo part = new PartBasicInfo(drawingNo, 1, startNumber + result.Parts.Count,
                    entry.PartName, string.Empty, entry.FrameKind, entry.Quantity, string.Empty,
                    string.Empty, entry.PartCode);

                part.Remark = BuildRemark(entry.Variety, entry.SpecialSize);
                // 特注列 = 1（特注品.json 的明细都是「追加対応」部品，统一标 1；特注寸法原文留在备注里对照）
                part.SpecialNote = SpecialNoteMark;
                // 按特注寸法写 H / W 范围（2199 ≦Ｗ → W下限 2199 / W上限 9999）
                ApplySpecialSize(part, entry.SpecialSize);
                part.SourceKind = PartSourceKind.CmdTz;
                part.SourceTag = PartSourceTag.CmdTz;
                // 来源表格文件：读 CSV 时写具体那个 特注品.csv 的完整路径，读 特注品.json 时写 特注品.json
                part.SourceFile = string.IsNullOrEmpty(entry.SourcePath)
                    ? (sourcePath ?? string.Empty)
                    : entry.SourcePath;
                part.PdfFile = pdfFile ?? string.Empty;
                part.VerifyStatus = PartVerifyStatus.NotChecked;

                result.Parts.Add(part);
            }

            AddCollectNotes(result, kindTexts, kindKeys.Count, useContains, developmentTexts, sourceName,
                drawingNo);

            return result;
        }

        /// <summary>
        /// 明细里有没有「開発番号 和 这个 PDF 名前缀 一致」的条目。
        /// 第 4 步对着「品種」为空的アッセンブリ図 时，用它判断还要不要按 開発番号 追加。
        /// </summary>
        public static bool HasMatchingDevelopmentNumber(IList<CmdTzEntry> entries, string drawingNo)
        {
            if (entries == null || string.IsNullOrWhiteSpace(drawingNo))
            {
                return false;
            }

            foreach (CmdTzEntry entry in entries)
            {
                if (entry == null)
                {
                    continue;
                }

                if (DevelopmentNumberMatches(entry.DevelopmentNumber, drawingNo))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 開発番号 がアッセンブリ図 の PDF 名（<paramref name="drawingNo"/>：拡張子なしの図番）の先頭と
        /// 一致するか。<c>I400/I402</c> のように複数書かれているときは、どれか 1 つと一致すれば true
        /// （= 2 つの開発番号）。全角 / 半角・空白・大文字小文字は归一化して比較する。
        /// </summary>
        public static bool DevelopmentNumberMatches(string developmentNumber, string drawingNo)
        {
            List<string> tokens = SplitDevelopmentNumbers(developmentNumber);

            if (tokens.Count == 0 || string.IsNullOrWhiteSpace(drawingNo))
            {
                return false;
            }

            string stem = NormalizeKey(drawingNo);

            if (stem.Length == 0)
            {
                return false;
            }

            foreach (string token in tokens)
            {
                string key = NormalizeKey(token);

                if (key.Length == 0)
                {
                    continue;
                }

                // 「開発番号 は PDF 名の先頭と一致する」（I400 → I400U10004 / I400Z10006 …）
                if (stem.StartsWith(key, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 開発番号 の文字列を 1 つずつに分ける：<c>I400/I402</c> → <c>I400</c> + <c>I402</c>。
        /// 区切りは半角 / 全角の <c>/</c>・カンマ・<c>、</c>・セミコロン・<c>・</c>・空白（全角含む）。
        /// 空文字 / 区切りだけ のときは空リスト。
        /// </summary>
        private static List<string> SplitDevelopmentNumbers(string developmentNumber)
        {
            List<string> tokens = new List<string>();

            if (string.IsNullOrWhiteSpace(developmentNumber))
            {
                return tokens;
            }

            string[] parts = developmentNumber.Split(DevelopmentNumberSeparators,
                StringSplitOptions.RemoveEmptyEntries);

            foreach (string part in parts)
            {
                string token = part.Trim();

                if (token.Length > 0)
                {
                    tokens.Add(token);
                }
            }

            return tokens;
        }

        /// <summary>開発番号 の区切り文字（<c>I400/I402</c> の <c>/</c> が本来の形）。</summary>
        private static readonly char[] DevelopmentNumberSeparators = new char[]
        {
            '/', '／', ',', '，', '、', ';', '；', '・', ' ', '\u3000', '\t', '\r', '\n'
        };

        /// <summary>
        /// 提示里用的来源名：明细带 <see cref="CmdTzEntry.SourcePath"/>（= 读的是 <c>特注品.csv</c>）
        /// 时返回「特注品.csv」，否则返回「特注品.json」。
        /// </summary>
        private static string GetEntrySourceName(IList<CmdTzEntry> entries)
        {
            if (entries != null)
            {
                foreach (CmdTzEntry entry in entries)
                {
                    if (entry != null && !string.IsNullOrEmpty(entry.SourcePath))
                    {
                        return CmdSpecialProductCsvExporter.CsvFileName;
                    }
                }
            }

            return FileName;
        }

        // ── 日志说明 ─────────────────────────────────────────────────────────

        /// <summary>把「命中 / 未命中 / 丢弃」的统计写成提示行（由调用方写进日志）。</summary>
        private static void AddCollectNotes(CmdTzPartResult result, IList<string> kindTexts, int kindCount,
            bool useContains, IList<string> developmentTexts, string sourceName, string drawingNo)
        {
            string label = string.IsNullOrEmpty(sourceName) ? FileName : sourceName;

            if (result.MatchedEntryCount == 0)
            {
                if (kindCount == 0 && (developmentTexts == null || developmentTexts.Count == 0))
                {
                    AddNote(result.Notes, label + "：没有带品種 / 開発番号 的明细");
                }
                else if (kindCount == 0)
                {
                    AddNote(result.Notes, string.Format(
                        "{0}：開発番号（{1}）都和 PDF 名「{2}」の先頭不一致，跳过",
                        label, JoinLimited(developmentTexts, 4), drawingNo ?? string.Empty));
                }
                else
                {
                    AddNote(result.Notes, string.Format(
                        "{0}：品種（{1}）都不在アッセンブリ図 的品種里，跳过",
                        label, JoinLimited(kindTexts, 4)));
                }
            }
            else if (result.MatchedKindTexts.Count > 0)
            {
                AddNote(result.Notes, string.Format("{0}：品種命中 {1} 条（命中品種 {2}{3}）", label,
                    result.MatchedEntryCount - result.DevelopmentMatchedCount,
                    JoinLimited(result.MatchedKindTexts, 4),
                    useContains ? "，按包含比较命中" : string.Empty));
            }

            if (result.DevelopmentMatchedCount > 0)
            {
                AddNote(result.Notes, string.Format(
                    "{0}：開発番号一致 {1} 条（開発番号 {2} ↔ PDF 名「{3}」の先頭）",
                    label, result.DevelopmentMatchedCount,
                    JoinLimited(result.MatchedDevelopmentNumbers, 4), drawingNo ?? string.Empty));
            }

            if (result.InvalidCodeRowCount > 0)
            {
                AddNote(result.Notes, string.Format("{0}：部品コード 为空 / 无效（不含英文字母）{1} 条，已跳过",
                    label, result.InvalidCodeRowCount));
            }

            if (result.NoNeedRowCount > 0)
            {
                AddNote(result.Notes, string.Format("{0}：明细写着「追加不要」{1} 条，没有追加到部品基本信息",
                    label, result.NoNeedRowCount));
            }

            if (result.SkippedRowCount > 0)
            {
                AddNote(result.Notes, string.Format(
                    "{0}：品種 + 部品名 + 部品コード + 枠区分 全部重复 {1} 条，已去重（枠区分 不同会各留一条）",
                    label, result.SkippedRowCount));
            }

            if (result.BlankKindCount > 0)
            {
                AddNote(result.Notes, string.Format("{0}：没有品種的明细 {1} 条（无法比对品種），已跳过",
                    label, result.BlankKindCount));
            }
        }

        /// <summary>备注文字：<c>品種：片引戸；特注寸法：2199 ≦Ｗ</c>（没有特注寸法时只写品種）。</summary>
        private static string BuildRemark(string kindText, string specialSize)
        {
            string remark = RemarkKindPrefix + (kindText ?? string.Empty).Trim();
            string size = (specialSize ?? string.Empty).Trim();

            if (size.Length > 0)
            {
                remark += "；" + RemarkSpecialSizePrefix + size;
            }

            return remark;
        }

        // ── 特注寸法 → H / W 范围 ────────────────────────────────────────────

        /// <summary>
        /// 把「追加対応特注寸法」（Excel 部品表原文，例如 <c>2199 ≦Ｗ</c>）解析成 H / W 的上下限
        /// 写进 <paramref name="part"/>：
        /// <list type="bullet">
        ///   <item><c>2199 ≦Ｗ</c>（只写下限）→ W下限 = 2199、W上限 = <see cref="SpecialSizeOpenUpper"/>（9999 固定）；</item>
        ///   <item><c>Ｗ ≦ 2199</c>（只写上限）→ W下限 = <b>空</b>（不补 0）、W上限 = 2199；</item>
        ///   <item><c>1800 ≦Ｗ ≦ 2000</c> → 两端都按写的不等号取；<c>＜</c>（开区间）各让 1
        ///         （<c>1299 ≦Ｗ ＜ 1749</c> → 1299 ~ 1748）；</item>
        ///   <item><c>Ｈ</c> 同理（写进 H下限 / H上限）；一行里 H 与 W 同时写也能分开取。</item>
        /// </list>
        /// 认不出的写法（没有数字、没有 Ｈ / Ｗ）一律留空，不猜。
        /// </summary>
        public static void ApplySpecialSize(PartBasicInfo part, string specialSize)
        {
            if (part == null)
            {
                return;
            }

            List<SpecialSizeToken> tokens = TokenizeSpecialSize(specialSize);
            double? heightMin = null;
            double? heightMax = null;
            double? widthMin = null;
            double? widthMax = null;

            for (int index = 0; index < tokens.Count; index++)
            {
                SpecialSizeToken token = tokens[index];

                if (token.Kind != SpecialSizeTokenKind.Axis)
                {
                    continue;
                }

                bool isHeight = string.Equals(token.Text, "H", StringComparison.Ordinal);
                double? min = isHeight ? heightMin : widthMin;
                double? max = isHeight ? heightMax : widthMax;

                // 左：「数字 不等号 変数」（2199 ≦Ｗ）→ 下限
                if (index >= 2 && tokens[index - 1].Kind == SpecialSizeTokenKind.Operator &&
                    tokens[index - 2].Kind == SpecialSizeTokenKind.Number)
                {
                    ApplyRelation(tokens[index - 1].Text, true, tokens[index - 2].Text, ref min, ref max);
                }

                // 右：「変数 不等号 数字」（Ｗ ≦ 2199）→ 上限
                if (index + 2 < tokens.Count && tokens[index + 1].Kind == SpecialSizeTokenKind.Operator &&
                    tokens[index + 2].Kind == SpecialSizeTokenKind.Number)
                {
                    ApplyRelation(tokens[index + 1].Text, false, tokens[index + 2].Text, ref min, ref max);
                }

                if (!min.HasValue && !max.HasValue)
                {
                    continue;
                }

                if (isHeight)
                {
                    heightMin = min;
                    heightMax = max;
                }
                else
                {
                    widthMin = min;
                    widthMax = max;
                }
            }

            // 只写下限时上限补固定值（2199 ≦Ｗ → 上限 9999）；只写上限时下限留空，不补 0
            FinalizeBound(ref heightMin, ref heightMax);
            FinalizeBound(ref widthMin, ref widthMax);

            part.HeightMin = FormatBound(heightMin);
            part.HeightMax = FormatBound(heightMax);
            part.WidthMin = FormatBound(widthMin);
            part.WidthMax = FormatBound(widthMax);
        }

        /// <summary>
        /// 只写了下限时上限补 <see cref="SpecialSizeOpenUpper"/>（9999）；只写了上限时下限<b>留空</b>
        /// （特注寸法没写下限 = 没有下限，画面 / 数据库 / 导出的 Excel 里都显示空，不再补 0）；
        /// 两边矛盾时交换；两边都没有就都留空（认不出的写法不猜）。
        /// </summary>
        private static void FinalizeBound(ref double? min, ref double? max)
        {
            if (min.HasValue && !max.HasValue)
            {
                max = SpecialSizeOpenUpper;
            }
            else if (min.HasValue && max.HasValue && min.Value > max.Value)
            {
                double swap = min.Value;
                min = max.Value;
                max = swap;
            }
        }

        /// <summary>
        /// 把一个「数字 不等号 変数」/「変数 不等号 数字」的条件并进 <paramref name="min"/> /
        /// <paramref name="max"/>。<paramref name="axisOnRight"/> = true 表示数字在左边（<c>2199 ≦Ｗ</c>）。
        /// <c>＜</c>（开区间）按下限 +1 / 上限 -1 处理；同一方向出现多次时取更严的那个。
        /// </summary>
        private static void ApplyRelation(string op, bool axisOnRight, string numberText,
            ref double? min, ref double? max)
        {
            double value;

            if (!double.TryParse(numberText, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                return;
            }

            string relation = op ?? string.Empty;

            if (axisOnRight)
            {
                // 「数字 不等号 変数」：数字 ≦ 変数 = 下限
                if (relation == "<=")
                {
                    SetLower(ref min, value);
                }
                else if (relation == "<")
                {
                    SetLower(ref min, value + 1);
                }
                else if (relation == ">=")
                {
                    SetUpper(ref max, value);
                }
                else if (relation == ">")
                {
                    SetUpper(ref max, value - 1);
                }
                else if (relation == "=")
                {
                    SetLower(ref min, value);
                    SetUpper(ref max, value);
                }
            }
            else
            {
                // 「変数 不等号 数字」：変数 ≦ 数字 = 上限
                if (relation == "<=")
                {
                    SetUpper(ref max, value);
                }
                else if (relation == "<")
                {
                    SetUpper(ref max, value - 1);
                }
                else if (relation == ">=")
                {
                    SetLower(ref min, value);
                }
                else if (relation == ">")
                {
                    SetLower(ref min, value + 1);
                }
                else if (relation == "=")
                {
                    SetLower(ref min, value);
                    SetUpper(ref max, value);
                }
            }
        }

        /// <summary>记下限（同一方向出现多次时取更严的 = 更大的）。</summary>
        private static void SetLower(ref double? min, double value)
        {
            min = !min.HasValue || value > min.Value ? value : min.Value;
        }

        /// <summary>记上限（同一方向出现多次时取更严的 = 更小的）。</summary>
        private static void SetUpper(ref double? max, double value)
        {
            max = !max.HasValue || value < max.Value ? value : max.Value;
        }

        /// <summary>把算出来的范围值写成文字（整数不带小数点，最多 3 位小数）；null → 空串。</summary>
        private static string FormatBound(double? value)
        {
            return value.HasValue
                ? Math.Round(value.Value, 3).ToString("0.###", CultureInfo.InvariantCulture)
                : string.Empty;
        }

        /// <summary>
        /// 特注寸法归一化：全角转半角、去空白、转大写（复用 <see cref="NormalizeKey"/>），
        /// 再把 <c>≦ ≧ ≤ ≥ ＜ ＞</c> 统一成 <c>&lt;= &gt;= &lt; &gt;</c>。
        /// </summary>
        private static string NormalizeSpecialSize(string value)
        {
            string text = NormalizeKey(value);

            if (text.Length == 0)
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder(text.Length + 8);

            foreach (char ch in text)
            {
                switch (ch)
                {
                    case '≦':
                    case '≤':
                        builder.Append("<=");
                        break;
                    case '≧':
                    case '≥':
                        builder.Append(">=");
                        break;
                    case '＜':
                        builder.Append('<');
                        break;
                    case '＞':
                        builder.Append('>');
                        break;
                    default:
                        builder.Append(ch);
                        break;
                }
            }

            return builder.ToString();
        }

        /// <summary>
        /// 把归一化后的特注寸法切成「数字 / 不等号 / Ｈ・Ｗ」记号，其它字（括弧、「かつ」等）直接丢掉。
        /// </summary>
        private static List<SpecialSizeToken> TokenizeSpecialSize(string specialSize)
        {
            List<SpecialSizeToken> tokens = new List<SpecialSizeToken>();
            string text = NormalizeSpecialSize(specialSize);
            int index = 0;

            while (index < text.Length)
            {
                char ch = text[index];

                if (char.IsDigit(ch) || ch == '.')
                {
                    int start = index;

                    while (index < text.Length && (char.IsDigit(text[index]) || text[index] == '.'))
                    {
                        index++;
                    }

                    tokens.Add(new SpecialSizeToken(SpecialSizeTokenKind.Number,
                        text.Substring(start, index - start)));

                    continue;
                }

                if (ch == '<' || ch == '>' || ch == '=')
                {
                    int start = index;

                    while (index < text.Length &&
                        (text[index] == '<' || text[index] == '>' || text[index] == '='))
                    {
                        index++;
                    }

                    tokens.Add(new SpecialSizeToken(SpecialSizeTokenKind.Operator,
                        text.Substring(start, index - start)));

                    continue;
                }

                if (ch == 'H' || ch == 'W')
                {
                    tokens.Add(new SpecialSizeToken(SpecialSizeTokenKind.Axis, ch.ToString()));
                    index++;

                    continue;
                }

                index++;
            }

            return tokens;
        }

        /// <summary>特注寸法切出来的记号种类。</summary>
        private enum SpecialSizeTokenKind
        {
            /// <summary>数字（含小数）。</summary>
            Number,

            /// <summary>不等号（<c>&lt;= &gt;= &lt; &gt; =</c>）。</summary>
            Operator,

            /// <summary>Ｈ / Ｗ。</summary>
            Axis
        }

        /// <summary>特注寸法切出来的一个记号。</summary>
        private struct SpecialSizeToken
        {
            public SpecialSizeToken(SpecialSizeTokenKind kind, string text)
            {
                Kind = kind;
                Text = text;
            }

            public SpecialSizeTokenKind Kind { get; private set; }

            public string Text { get; private set; }
        }

        // ── 追加不要 ─────────────────────────────────────────────────────────

        /// <summary>
        /// 明细里带「追加不要」这类字样（写在 品種 / 部品名 / 枠区分 / 部品コード /
        /// 追加対応特注寸法 任一处）→ 这张 Excel 明确说不要追加，整条跳过。
        /// </summary>
        private static bool IsNoNeedEntry(CmdTzEntry entry)
        {
            if (entry == null)
            {
                return false;
            }

            return ContainsNoNeedMark(entry.Variety) || ContainsNoNeedMark(entry.PartName) ||
                ContainsNoNeedMark(entry.FrameKind) || ContainsNoNeedMark(entry.PartCode) ||
                ContainsNoNeedMark(entry.SpecialSize);
        }

        /// <summary>
        /// 文字里是否含 <see cref="NoNeedMarks"/> 里的任一个；判定用 <see cref="NormalizeKey"/>
        /// （全角转半角、去空白、转大写），所以「追加 不要」这种中间带空格的写法也能命中。
        /// <para>
        /// 【CMD 分析】最前面的「特注品 CSV 生成」也用它：Excel 部品表里写着「追加不要」的行
        /// 不写进 <c>特注品.csv</c>（与第 4 步 特注品.json 的口径一致）。
        /// </para>
        /// </summary>
        internal static bool ContainsNoNeedMark(string value)
        {
            string key = NormalizeKey(value);

            if (key.Length == 0)
            {
                return false;
            }

            foreach (string mark in NoNeedMarks)
            {
                if (key.IndexOf(mark, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>往「命中品種」列表里加一个（忽略大小写去重）。</summary>
        private static void AddKindText(IList<string> texts, string kindText)
        {
            string text = (kindText ?? string.Empty).Trim();

            if (text.Length == 0)
            {
                return;
            }

            foreach (string existing in texts)
            {
                if (string.Equals(existing, text, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            texts.Add(text);
        }

        // ── 归一化 ───────────────────────────────────────────────────────────

        /// <summary>
        /// 匹配用的归一化（与第 3 步 <c>CmdInstructionPartCollector</c>、
        /// <see cref="CmdKindMatcher.NormalizeKey"/> 同一套）：
        /// 全角 ASCII（含全角数字 / 字母）转半角，去掉空白，统一大写。
        /// </summary>
        private static string NormalizeKey(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder(value.Length);

            foreach (char ch in value)
            {
                char current = ch;

                if (ch >= '\uFF01' && ch <= '\uFF5E')
                {
                    current = (char)(ch - 0xFEE0);
                }
                else if (ch == '\u3000')
                {
                    current = ' ';
                }

                if (current == ' ' || current == '\t' || current == '\r' || current == '\n')
                {
                    continue;
                }

                builder.Append(current);
            }

            return builder.ToString().ToUpperInvariant();
        }

        /// <summary>
        /// 「品種」为空、或只写了占位内容（<c>―</c> / <c>-</c> / <c>／</c> / <c>・</c> /
        /// <c>共 通</c> / <c>なし</c> / <c>無</c> …）= 没有品種，无法比对分类依据。
        /// </summary>
        private static bool IsBlankKind(string kindKey)
        {
            if (string.IsNullOrEmpty(kindKey))
            {
                return true;
            }

            if (string.Equals(kindKey, CmdInstructionPartCollector.SharedKindText, StringComparison.Ordinal) ||
                string.Equals(kindKey, "なし", StringComparison.Ordinal) ||
                string.Equals(kindKey, "ナシ", StringComparison.Ordinal) ||
                string.Equals(kindKey, "無", StringComparison.Ordinal))
            {
                return true;
            }

            foreach (char ch in kindKey)
            {
                if (ch == '-' || ch == '\u2015' || ch == '\u2014' || ch == '/' ||
                    ch == '\u30FB' || ch == '~' || ch == '*' || ch == '_' || ch == '.')
                {
                    continue;
                }

                return false;
            }

            return true;
        }

        /// <summary>
        /// 部品コード 是否有效：去掉空白、全角转半角并大写后，必须至少含一个英文字母（A-Z）。
        /// 因此「空」「―」「-」「/」「・」等占位符、纯数字都判为无效（与第 3 步同一规则）。
        /// </summary>
        private static bool IsValidPartCode(string value)
        {
            string key = NormalizeKey(value);

            if (key.Length == 0)
            {
                return false;
            }

            foreach (char ch in key)
            {
                if (ch >= 'A' && ch <= 'Z')
                {
                    return true;
                }
            }

            return false;
        }

        // ── 小工具 ───────────────────────────────────────────────────────────

        /// <summary>取 JSON 对象里的文字字段（缺字段 / null 时返回空串，数字按不变文化转文字）。</summary>
        private static string GetText(Dictionary<string, object> row, string key)
        {
            object value;

            if (row == null || !row.TryGetValue(key, out value) || value == null)
            {
                return string.Empty;
            }

            string text = value as string;

            return text != null
                ? text.Trim()
                : Convert.ToString(value, CultureInfo.InvariantCulture).Trim();
        }

        /// <summary>取 JSON 对象里的整数字段（读不出来时为 0）。</summary>
        private static int GetInt(Dictionary<string, object> row, string key)
        {
            int value;

            return int.TryParse(GetText(row, key), NumberStyles.Integer, CultureInfo.InvariantCulture,
                out value)
                ? value
                : 0;
        }

        /// <summary>加一条提示（空串忽略）。</summary>
        private static void AddNote(IList<string> notes, string text)
        {
            if (notes == null || string.IsNullOrEmpty(text))
            {
                return;
            }

            notes.Add(text);
        }

        /// <summary>把文字列表拼成 <c>a、b、c</c>，超过 <paramref name="limit"/> 个时加「…」。</summary>
        private static string JoinLimited(IList<string> texts, int limit)
        {
            if (texts == null || texts.Count == 0)
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder();

            for (int index = 0; index < texts.Count; index++)
            {
                if (index >= limit)
                {
                    builder.Append("…");

                    break;
                }

                if (builder.Length > 0)
                {
                    builder.Append("、");
                }

                builder.Append(texts[index]);
            }

            return builder.ToString();
        }

        /// <summary>図番去空白（清单里可能写成 <c>H310 U10004</c>）。</summary>
        private static string CleanDrawingNo(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder(value.Length);

            foreach (char ch in value)
            {
                if (char.IsWhiteSpace(ch) || (int)ch == 0xFEFF)
                {
                    continue;
                }

                builder.Append(ch);
            }

            return builder.ToString();
        }

        // ── CSV 读取（PdfInfoList.txt：RFC 4180 + BOM，字段内换行已压成 ~） ──

        /// <summary>读一份 CSV（含表头行），交给 <see cref="ParseCsvLine"/> 按行拆分。</summary>
        private static List<string[]> ReadCsv(string path)
        {
            List<string[]> rows = new List<string[]>();

            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                rows.Add(ParseCsvLine(line).ToArray());
            }

            return rows;
        }

        /// <summary>按 CSV 规则拆分一行（支持双引号包裹与 "" 转义）。</summary>
        private static List<string> ParseCsvLine(string line)
        {
            List<string> fields = new List<string>();
            StringBuilder current = new StringBuilder();
            bool inQuotes = false;

            if (line == null)
            {
                return fields;
            }

            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];

                if (inQuotes)
                {
                    if (c == '\"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '\"')
                        {
                            current.Append('\"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        current.Append(c);
                    }

                    continue;
                }

                if (c == '\"')
                {
                    inQuotes = true;
                }
                else if (c == ',')
                {
                    fields.Add(current.ToString());
                    current.Length = 0;
                }
                else
                {
                    current.Append(c);
                }
            }

            fields.Add(current.ToString());

            return fields;
        }

        /// <summary>按归一化后的列名找列下标（找不到返回 -1）。</summary>
        private static int IndexOfHeader(string[] header, string name)
        {
            if (header == null || string.IsNullOrEmpty(name))
            {
                return -1;
            }

            string target = NormalizeHeader(name);

            for (int index = 0; index < header.Length; index++)
            {
                if (string.Equals(NormalizeHeader(header[index]), target, StringComparison.Ordinal))
                {
                    return index;
                }
            }

            return -1;
        }

        /// <summary>表头归一化：去掉所有空白（含换行）与 BOM 残留。</summary>
        private static string NormalizeHeader(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder(value.Length);

            foreach (char c in value)
            {
                if (char.IsWhiteSpace(c) || (int)c == 0xFEFF)
                {
                    continue;
                }

                builder.Append(c);
            }

            return builder.ToString();
        }

        /// <summary>安全取格子（列不存在时返回空串）。</summary>
        private static string Cell(string[] row, int index)
        {
            if (row == null || index < 0 || index >= row.Length || row[index] == null)
            {
                return string.Empty;
            }

            return row[index];
        }

        /// <summary>整行都是空串时视为空行。</summary>
        private static bool IsEmptyRow(string[] row)
        {
            if (row == null)
            {
                return true;
            }

            foreach (string cell in row)
            {
                if (!string.IsNullOrWhiteSpace(cell))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>表头拼成一行文字（日志用）。</summary>
        private static string JoinHeader(string[] header)
        {
            if (header == null || header.Length == 0)
            {
                return string.Empty;
            }

            return string.Join(" / ", header);
        }
    }
}
