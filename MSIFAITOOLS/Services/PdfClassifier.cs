using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MSIFAITOOLS.Services
{
    /// <summary>图纸分类（与 PdfInfoList.txt 的「图面分类」列一一对应）。</summary>
    internal enum PdfCategory
    {
        /// <summary>基本図。</summary>
        Basic,

        /// <summary>加工図。</summary>
        Machining,

        /// <summary>アッセンブリ図。</summary>
        Assembly,

        /// <summary>要領図。</summary>
        Instruction,

        /// <summary>未知（清单里没有该文件，或清单的「图面分类」列为空，画面上标黄提示）。</summary>
        Unknown
    }

    /// <summary>分类的显示名称与解析（画面、日志、PdfInfoList.txt 共用同一套文字）。</summary>
    internal static class PdfCategoryNames
    {
        /// <summary>基本図。</summary>
        public const string Basic = "基本図";

        /// <summary>加工図。</summary>
        public const string Machining = "加工図";

        /// <summary>アッセンブリ図。</summary>
        public const string Assembly = "アッセンブリ図";

        /// <summary>要領図。</summary>
        public const string Instruction = "要領図";

        /// <summary>未知。</summary>
        public const string Unknown = "未知";

        /// <summary>全部分类名称（未知固定在最后）。</summary>
        public static readonly string[] All = new string[] { Basic, Machining, Assembly, Instruction, Unknown };

        /// <summary>取分类的显示名称。</summary>
        public static string GetName(PdfCategory category)
        {
            switch (category)
            {
                case PdfCategory.Basic:
                    return Basic;

                case PdfCategory.Machining:
                    return Machining;

                case PdfCategory.Assembly:
                    return Assembly;

                case PdfCategory.Instruction:
                    return Instruction;

                default:
                    return Unknown;
            }
        }

        /// <summary>把界面上的分类文字解析回枚举；无法识别时返回 Unknown。</summary>
        public static PdfCategory Parse(string name)
        {
            string value = (name ?? string.Empty).Trim();

            if (string.Equals(value, Basic, StringComparison.Ordinal))
            {
                return PdfCategory.Basic;
            }

            if (string.Equals(value, Machining, StringComparison.Ordinal))
            {
                return PdfCategory.Machining;
            }

            if (string.Equals(value, Assembly, StringComparison.Ordinal))
            {
                return PdfCategory.Assembly;
            }

            if (string.Equals(value, Instruction, StringComparison.Ordinal))
            {
                return PdfCategory.Instruction;
            }

            return PdfCategory.Unknown;
        }
    }

    /// <summary>单个 PDF 的分类结果（来自 PdfInfoList.txt 分类清单）。</summary>
    internal sealed class PdfClassification
    {
        public PdfClassification(string filePath, PdfCategory category, string evidence, bool isAutomatic)
            : this(filePath, category, evidence, null, isAutomatic)
        {
        }

        /// <param name="filePath">PDF 文件的完整路径。</param>
        /// <param name="category">图面分类。</param>
        /// <param name="evidence">分类依据（清单「分类依据」列原文）。</param>
        /// <param name="kind">
        /// 品種（清单「品種」列原文）。传 <c>null</c> = 没有「品種」列（老清单 / 外部构造），
        /// <see cref="Kind"/> 退回 <paramref name="evidence"/>；
        /// 传空串 = 清单有「品種」列但这一格是空（= 没有品種，<b>不再</b>退回分类依据）。
        /// </param>
        /// <param name="isAutomatic">是否来自分类清单。</param>
        public PdfClassification(string filePath, PdfCategory category, string evidence, string kind, bool isAutomatic)
        {
            FilePath = filePath;
            Category = category;
            Evidence = evidence ?? string.Empty;
            // null = 调用方没有品種可用（老清单 / 外部构造）→ 退回分类依据；
            // 空串 = 清单里有「品種」列但这一格是空 → 保持空（CMD 分析据此判定「没有品種」）
            Kind = kind == null ? Evidence : kind.Trim();
            IsAutomatic = isAutomatic;
        }

        /// <summary>PDF 文件的完整路径。</summary>
        public string FilePath { get; private set; }

        /// <summary>文件名（含扩展名）。</summary>
        public string FileName
        {
            get { return Path.GetFileName(FilePath); }
        }

        /// <summary>図番号（文件名去掉扩展名）。</summary>
        public string Stem
        {
            get { return Path.GetFileNameWithoutExtension(FilePath); }
        }

        /// <summary>当前分类。</summary>
        public PdfCategory Category { get; private set; }

        /// <summary>判定依据说明（分类清单「分类依据」列的原文）。</summary>
        public string Evidence { get; private set; }

        /// <summary>
        /// 品種（分类清单「品種」列的原文）——【CMD 分析】第 3 / 4 步按这一列判断
        /// 「某条部品 / 特注品明细属不属于这张图」。
        /// <para>
        /// <b>以清单「品種」列为准</b>：清单里有这一列时就用它（这一格为空 = 没有品種，
        /// <b>不</b>退回「分类依据」）；只有清单里<b>没有「品種」列</b>（改动前生成的老清单）时
        /// 才退回 <see cref="Evidence"/>，老清单不用重跑也能用。
        /// </para>
        /// </summary>
        public string Kind { get; private set; }

        /// <summary>是否来自分类清单（画面已不提供改判，当前恒为 true）。</summary>
        public bool IsAutomatic { get; private set; }

        /// <summary>是否为未知（画面上标黄提示分类清单里没有该图的记录）。</summary>
        public bool NeedsUserChoice
        {
            get { return Category == PdfCategory.Unknown; }
        }

        /// <summary>当前分类的显示名称。</summary>
        public string CategoryName
        {
            get { return PdfCategoryNames.GetName(Category); }
        }

        /// <summary>手工指定分类（画面已不提供改判，保留给外部工具 / 将来使用）。</summary>
        public void ApplyManualChoice(PdfCategory category)
        {
            Category = category;
            Evidence = "用户指定";
            IsAutomatic = false;
        }
    }

    /// <summary>
    /// 图纸分类清单的读取与统计（不做规则判定，不改动 / 移动 PDF 文件，也不写回清单）。
    /// <para>
    /// 分类来源是外部（CadPartSplitter 等）生成的 PdfInfoList.txt，主清单为
    /// &lt;输出根目录&gt;\classify\PdfInfoList.txt，含「図番号 / 文件名 / 图面分类 / 分类依据 / 品種」五列
    /// （UTF-8 带 BOM、RFC 4180，列按表头名定位，顺序不限）。清单的维护由外部工程负责，本工具只读。
    /// </para>
    /// <para>
    /// <b>品種只认「品種」列</b>：清单更新后（新增了「品種」列），【CMD 分析】第 3 / 4 步
    /// 一律用该列的原文做品種比对，<b>不再</b>从「分类依据」列的文字里推断品種；
    /// 只有老清单（连「品種」列都没有）才退回「分类依据」列。
    /// </para>
    /// <para>
    /// 主清单里没有某个 PDF 时，退回读该图自己的
    /// &lt;输出根目录&gt;\&lt;図番号&gt;\PdfInfoList.txt（CadPartSplitter 的单图清单，列更多，按表头名取列）；
    /// 两处都没有则记为未知（画面上标黄），需在上游工具的分类清单里补充。
    /// </para>
    /// </summary>
    internal static class PdfClassifier
    {
        /// <summary>分类清单所在子文件夹名（&lt;输出根目录&gt;\classify）。</summary>
        public const string ClassifyFolderName = "classify";

        /// <summary>分类清单文件名（主清单与单图清单同名）。</summary>
        public const string PdfInfoListFileName = "PdfInfoList.txt";

        /// <summary>清单表头里的図番号列名。</summary>
        private const string HeaderDrawingNo = "図番号";

        /// <summary>清单表头里的文件名列名。</summary>
        private const string HeaderFileName = "文件名";

        /// <summary>清单表头里的图面分类列名。</summary>
        private const string HeaderCategory = "图面分类";

        /// <summary>清单表头里的分类依据列名。</summary>
        private const string HeaderEvidence = "分类依据";

        /// <summary>清单表头里的品種列名（老清单没有这一列 → 退回「分类依据」）。</summary>
        private const string HeaderKind = "品種";

        /// <summary>清单里一条记录（图面分类 + 分类依据 + 品種）。</summary>
        private sealed class PdfInfoEntry
        {
            public PdfInfoEntry(PdfCategory category, string evidence, string kind)
            {
                Category = category;
                Evidence = evidence ?? string.Empty;
                // 品種只认「品種」列：清单没有这一列时，调用方先用「分类依据」原文代替传进来；
                // 有这一列时即使这一格是空也保持空（= 没有品種），不再退回「分类依据」
                Kind = (kind ?? string.Empty).Trim();
            }

            /// <summary>图面分类。</summary>
            public PdfCategory Category { get; private set; }

            /// <summary>分类依据（清单原文）。</summary>
            public string Evidence { get; private set; }

            /// <summary>
            /// 品種（清单「品種」列原文）。清单没有这一列时为「分类依据」列原文；
            /// 有这一列但这一格是空时为空串（= 没有品種）。
            /// </summary>
            public string Kind { get; private set; }
        }

        /// <summary>计算主清单完整路径：&lt;输出根目录&gt;\classify\PdfInfoList.txt（只算路径，不建目录）。</summary>
        /// <param name="outputRoot">分解输出根目录（&lt;文件夹&gt;\AiAppData）。</param>
        public static string GetInfoListPath(string outputRoot)
        {
            if (string.IsNullOrWhiteSpace(outputRoot))
            {
                return string.Empty;
            }

            return Path.Combine(outputRoot, ClassifyFolderName, PdfInfoListFileName);
        }

        /// <summary>计算单图清单完整路径：&lt;输出根目录&gt;\&lt;図番号&gt;\PdfInfoList.txt（只算路径）。</summary>
        /// <param name="outputRoot">分解输出根目录（&lt;文件夹&gt;\AiAppData）。</param>
        /// <param name="stem">図番号（PDF 文件名去掉扩展名）。</param>
        public static string GetDrawingInfoListPath(string outputRoot, string stem)
        {
            if (string.IsNullOrWhiteSpace(outputRoot) || string.IsNullOrWhiteSpace(stem))
            {
                return string.Empty;
            }

            return Path.Combine(outputRoot, stem, PdfInfoListFileName);
        }

        /// <summary>
        /// 读取分类清单，为指定 PDF 集合生成分类列表（顺序与 pdfNames 一致）。
        /// <para>三级查找：主清单（classify\PdfInfoList.txt）→ 该图的单图清单 → 未知。</para>
        /// </summary>
        /// <param name="folder">PDF 所在文件夹（pdfNames 为完整路径时可为 null）。</param>
        /// <param name="pdfNames">PDF 文件名或完整路径集合。</param>
        /// <param name="outputRoot">分解输出根目录（&lt;文件夹&gt;\AiAppData）。</param>
        public static IList<PdfClassification> LoadInfoList(string folder, IEnumerable<string> pdfNames,
            string outputRoot)
        {
            List<PdfClassification> items = new List<PdfClassification>();

            if (pdfNames == null)
            {
                return items;
            }

            string infoListPath = GetInfoListPath(outputRoot);
            Dictionary<string, PdfInfoEntry> infoList = ReadInfoList(infoListPath);

            foreach (string name in pdfNames)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                string path = Path.IsPathRooted(name) || string.IsNullOrEmpty(folder)
                    ? name
                    : Path.Combine(folder, name);

                // 図番号 = 文件名去掉扩展名，也是清单里的主键
                string stem = Path.GetFileNameWithoutExtension(path);
                PdfInfoEntry entry = FindEntry(infoList, stem);

                if (entry == null)
                {
                    // 主清单里没有 → 读该图自己的单图清单（CadPartSplitter 的 PdfInfoList.txt）
                    entry = FindEntry(ReadInfoList(GetDrawingInfoListPath(outputRoot, stem)), stem);
                }

                if (entry != null)
                {
                    string evidence = entry.Evidence;

                    if (entry.Category == PdfCategory.Unknown && evidence.Length == 0)
                    {
                        evidence = PdfInfoListFileName + " 的「图面分类」列为空";
                    }

                    items.Add(new PdfClassification(path, entry.Category, evidence, entry.Kind, true));
                    continue;
                }

                items.Add(new PdfClassification(path, PdfCategory.Unknown,
                    infoList == null
                        ? "未找到分类清单：" + infoListPath
                        : PdfInfoListFileName + " 中没有「" + stem + "」的记录",
                    true));
            }

            return items;
        }

        /// <summary>按図番号取清单记录（図番号 / 文件名去扩展名都已登记为键）。</summary>
        private static PdfInfoEntry FindEntry(Dictionary<string, PdfInfoEntry> entries, string stem)
        {
            if (entries == null || string.IsNullOrWhiteSpace(stem))
            {
                return null;
            }

            PdfInfoEntry entry;

            return entries.TryGetValue(stem, out entry) ? entry : null;
        }

        /// <summary>
        /// 读取主清单（<c>&lt;输出根目录&gt;\classify\PdfInfoList.txt</c>）里指定「图面分类」的図番号，
        /// 按清单顺序返回（去重）；「図番号」列为空时取「文件名」去掉扩展名。
        /// <para>
        /// 供【CMD 分析】遍历「図面分类 = アッセンブリ図」的记录用：清单存在但读不到表头
        /// （缺「図番号 / 文件名」或「图面分类」列）时返回空列表，调用方自行退回一览数据。
        /// </para>
        /// </summary>
        /// <param name="outputRoot">分解输出根目录（&lt;文件夹&gt;\AiAppData）。</param>
        /// <param name="category">要筛选的图面分类（如 <see cref="PdfCategory.Assembly"/>）。</param>
        public static List<string> ReadDrawingNumbers(string outputRoot, PdfCategory category)
        {
            List<string> numbers = new List<string>();
            string path = GetInfoListPath(outputRoot);

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return numbers;
            }

            string[] lines;

            try
            {
                lines = File.ReadAllLines(path, Encoding.UTF8);
            }
            catch (IOException)
            {
                return numbers;
            }
            catch (UnauthorizedAccessException)
            {
                return numbers;
            }

            if (lines.Length == 0)
            {
                return numbers;
            }

            List<string> header = ParseCsvLine(lines[0]);
            int drawingNoIndex = IndexOfHeader(header, HeaderDrawingNo);
            int fileNameIndex = IndexOfHeader(header, HeaderFileName);
            int categoryIndex = IndexOfHeader(header, HeaderCategory);
            int keyIndex = drawingNoIndex >= 0 ? drawingNoIndex : fileNameIndex;

            if (keyIndex < 0 || categoryIndex < 0)
            {
                return numbers;
            }

            string categoryName = PdfCategoryNames.GetName(category);
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int lineIndex = 1; lineIndex < lines.Length; lineIndex++)
            {
                List<string> fields = ParseCsvLine(lines[lineIndex]);

                // 与 PdfCategoryNames.Parse 同一套文字，只认「图面分类」列原文等于该分类的行
                if (!string.Equals(GetField(fields, categoryIndex).Trim(), categoryName, StringComparison.Ordinal))
                {
                    continue;
                }

                string key = GetField(fields, keyIndex).Trim();

                if (drawingNoIndex < 0)
                {
                    key = Path.GetFileNameWithoutExtension(key);
                }

                if (key.Length == 0 || !seen.Add(key))
                {
                    continue;
                }

                numbers.Add(key);
            }

            return numbers;
        }

        /// <summary>
        /// 读取清单里指定 PDF 的「図番号」列原文（【部品基本信息】画面「参照元」列用）。
        /// <para>
        /// 查找顺序：主清单（<c>&lt;输出根目录&gt;\classify\PdfInfoList.txt</c>）→
        /// 该图自己的单图清单（<c>&lt;输出根目录&gt;\&lt;図番号&gt;\PdfInfoList.txt</c>）→ 空串。
        /// 两个清单都按「文件名（去扩展名）→ 図番号」匹配；PDF 文件名常写成「図番 + 标题」
        /// （<c>H310U10034_枠 …</c>），所以「图番是对方的前缀且后面不是数字」也算同一张图。
        /// 单图清单通常只有这一张图的 1 条记录，匹配不上时直接取那一条。
        /// </para>
        /// </summary>
        /// <param name="outputRoot">分解输出根目录（&lt;文件夹&gt;\AiAppData）。</param>
        /// <param name="stem">PDF 文件名去掉扩展名（画面的「図番」）。</param>
        /// <returns>清单「図番号」列的原文；清单不存在 / 没有该图的记录时返回空串。</returns>
        public static string ResolveDrawingNo(string outputRoot, string stem)
        {
            if (string.IsNullOrWhiteSpace(outputRoot) || string.IsNullOrWhiteSpace(stem))
            {
                return string.Empty;
            }

            string drawingNo = FindDrawingNo(GetInfoListPath(outputRoot), stem, false);

            if (drawingNo.Length > 0)
            {
                return drawingNo;
            }

            return FindDrawingNo(GetDrawingInfoListPath(outputRoot, stem), stem, true);
        }

        /// <summary>
        /// 在一个清单文件里找指定 PDF 的「図番号」（见 <see cref="ResolveDrawingNo"/>）。
        /// </summary>
        /// <param name="path">清单完整路径。</param>
        /// <param name="stem">PDF 文件名去掉扩展名。</param>
        /// <param name="singleDrawingList">
        /// true = 单图清单（&lt;図番号&gt;\PdfInfoList.txt）：只有 1 条记录且匹配不上时直接取那一条；
        /// false = 主清单：匹配不上就返回空串（不能把别的图的図番号当成这一张的）。
        /// </param>
        private static string FindDrawingNo(string path, string stem, bool singleDrawingList)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return string.Empty;
            }

            string[] lines;

            try
            {
                lines = File.ReadAllLines(path, Encoding.UTF8);
            }
            catch (IOException)
            {
                return string.Empty;
            }
            catch (UnauthorizedAccessException)
            {
                return string.Empty;
            }

            if (lines.Length == 0)
            {
                return string.Empty;
            }

            List<string> header = ParseCsvLine(lines[0]);
            int drawingNoIndex = IndexOfHeader(header, HeaderDrawingNo);
            int fileNameIndex = IndexOfHeader(header, HeaderFileName);

            if (drawingNoIndex < 0 && fileNameIndex < 0)
            {
                return string.Empty;
            }

            string firstDrawingNo = string.Empty;
            int dataCount = 0;

            for (int lineIndex = 1; lineIndex < lines.Length; lineIndex++)
            {
                List<string> fields = ParseCsvLine(lines[lineIndex]);
                string drawingNo = GetField(fields, drawingNoIndex).Trim();
                string fileName = Path.GetFileNameWithoutExtension(
                    GetField(fields, fileNameIndex).Trim());

                if (drawingNo.Length == 0 && fileName.Length == 0)
                {
                    continue;
                }

                dataCount++;

                if (drawingNo.Length == 0)
                {
                    drawingNo = fileName;
                }

                if (firstDrawingNo.Length == 0)
                {
                    firstDrawingNo = drawingNo;
                }

                if (IsSameDrawing(fileName, stem) || IsSameDrawing(drawingNo, stem))
                {
                    return drawingNo;
                }
            }

            // 单图清单（<図番号>\PdfInfoList.txt）就是这一张图的清单，通常只有 1 条记录：
            // PDF 文件名带标题 / 清单写法不同导致没匹配上时，直接取那一条
            return singleDrawingList && dataCount == 1 ? firstDrawingNo : string.Empty;
        }

        /// <summary>
        /// 清单里的名字（文件名去扩展名 / 図番号）是不是画面上的「図番」（PDF 文件名去扩展名）：
        /// 完全一致，或一方是另一方的前缀且后面不是数字（「図番 + 标题」的文件名）。
        /// </summary>
        private static bool IsSameDrawing(string candidate, string stem)
        {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(stem))
            {
                return false;
            }

            if (string.Equals(candidate, stem, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return IsDrawingNoPrefix(candidate, stem) || IsDrawingNoPrefix(stem, candidate);
        }

        /// <summary>
        /// <paramref name="fileName"/> 是否以 <paramref name="drawingNo"/> 开头且后面不是数字
        /// （免得短一位的图番误命中长图番：<c>H310U1001</c> 不会命中 <c>H310U10010</c>）。
        /// </summary>
        private static bool IsDrawingNoPrefix(string fileName, string drawingNo)
        {
            if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(drawingNo) ||
                !fileName.StartsWith(drawingNo, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (fileName.Length == drawingNo.Length)
            {
                return true;
            }

            return !char.IsDigit(fileName[drawingNo.Length]);
        }

        /// <summary>
        /// 读取清单文件 → 以図番号为键的记录表；文件不存在或读取失败时返回 null。
        /// 列按表头名定位，所以五列主清单、老的四列清单与列更多的单图清单都能读；
        /// <b>品種以「品種」列为准</b>（有这一列时这一格为空 = 没有品種，不退回「分类依据」），
        /// 只有清单里<b>没有「品種」列</b>时才退回「分类依据」列。
        /// </summary>
        /// <param name="path">清单完整路径。</param>
        private static Dictionary<string, PdfInfoEntry> ReadInfoList(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return null;
            }

            string[] lines;

            try
            {
                lines = File.ReadAllLines(path, Encoding.UTF8);
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }

            Dictionary<string, PdfInfoEntry> entries =
                new Dictionary<string, PdfInfoEntry>(StringComparer.OrdinalIgnoreCase);

            if (lines.Length == 0)
            {
                return entries;
            }

            // 表头定位列号（第 1 行为表头）
            List<string> header = ParseCsvLine(lines[0]);
            int drawingNoIndex = IndexOfHeader(header, HeaderDrawingNo);
            int fileNameIndex = IndexOfHeader(header, HeaderFileName);
            int categoryIndex = IndexOfHeader(header, HeaderCategory);
            int evidenceIndex = IndexOfHeader(header, HeaderEvidence);
            int kindIndex = IndexOfHeader(header, HeaderKind);
            int keyIndex = drawingNoIndex >= 0 ? drawingNoIndex : fileNameIndex;

            if (keyIndex < 0 || categoryIndex < 0)
            {
                return entries;
            }

            for (int lineIndex = 1; lineIndex < lines.Length; lineIndex++)
            {
                List<string> fields = ParseCsvLine(lines[lineIndex]);
                string key = GetField(fields, keyIndex).Trim();

                if (key.Length == 0)
                {
                    continue;
                }

                string evidence = GetField(fields, evidenceIndex).Trim();

                // 品種以「品種」列为准：清单有这一列时直接用（这一格为空 = 没有品種）；
                // 只有清单里没有「品種」列（改动前的老清单）才用「分类依据」原文代替
                string kind = kindIndex >= 0 ? GetField(fields, kindIndex).Trim() : evidence;

                PdfInfoEntry entry = new PdfInfoEntry(
                    PdfCategoryNames.Parse(GetField(fields, categoryIndex)), evidence, kind);
                entries[key] = entry;

                // 文件名（去扩展名）也登记一次：清单里「図番号」与「文件名」不一致时仍能找到
                string fileStem = Path.GetFileNameWithoutExtension(GetField(fields, fileNameIndex).Trim());

                if (fileStem.Length > 0)
                {
                    entries[fileStem] = entry;
                }
            }

            return entries;
        }

        /// <summary>取指定列的值（列不存在或为 null 时返回空串）。</summary>
        private static string GetField(List<string> fields, int index)
        {
            if (fields == null || index < 0 || index >= fields.Count)
            {
                return string.Empty;
            }

            return fields[index] ?? string.Empty;
        }

        /// <summary>在表头里找列名（忽略空白与 BOM 残留）；找不到时返回 -1。</summary>
        private static int IndexOfHeader(List<string> header, string name)
        {
            if (header == null)
            {
                return -1;
            }

            for (int index = 0; index < header.Count; index++)
            {
                if (string.Equals(NormalizeHeader(header[index]), name, StringComparison.Ordinal))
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
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"')
                        {
                            current.Append('"');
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

                if (c == '"')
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

        /// <summary>统计指定分类的数量。</summary>
        public static int Count(IList<PdfClassification> items, PdfCategory category)
        {
            if (items == null)
            {
                return 0;
            }

            int count = 0;

            foreach (PdfClassification item in items)
            {
                if (item != null && item.Category == category)
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>生成分类数量汇总文字，如「基本図 2 / 加工図 1 / アッセンブリ図 1 / 要領図 0 / 未知 3」。</summary>
        public static string BuildSummaryText(IList<PdfClassification> items)
        {
            return string.Format("{0} {1} / {2} {3} / {4} {5} / {6} {7} / {8} {9}",
                PdfCategoryNames.Basic, Count(items, PdfCategory.Basic),
                PdfCategoryNames.Machining, Count(items, PdfCategory.Machining),
                PdfCategoryNames.Assembly, Count(items, PdfCategory.Assembly),
                PdfCategoryNames.Instruction, Count(items, PdfCategory.Instruction),
                UiText.Translate(PdfCategoryNames.Unknown), Count(items, PdfCategory.Unknown));
        }
    }
}
