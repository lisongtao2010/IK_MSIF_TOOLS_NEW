using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MSIFAITOOLS.Services
{
    /// <summary>
    /// 一个部品明细来源文件及其对应的页码（&lt;図番&gt;\ = 第 1 页，&lt;図番&gt;_P2\ = 第 2 页 …）。
    /// 两种来源：
    /// <list type="bullet">
    ///   <item><c>01_アッセンブリ図_部品機能情報.csv</c> 这类 CadPartSplitter 规范清单 —— 第 1 行就是表头
    ///     （<see cref="ScanHeader"/> = false）；</item>
    ///   <item><c>tables\table_NN.csv</c> —— 一张有线表格的原始格子矩阵（一格一列，合并单元格文字在左上角），
    ///     表头不一定在第 1 行，也不是每张表都是部品表（<see cref="ScanHeader"/> = true）。</item>
    /// </list>
    /// </summary>
    internal sealed class CmdPartSource
    {
        public CmdPartSource(string filePath, int page)
        {
            FilePath = filePath ?? string.Empty;
            Page = page < 1 ? 1 : page;
        }

        /// <summary>来源文件的完整路径（规范清单或 <c>tables\table_NN.csv</c>）。</summary>
        public string FilePath { get; private set; }

        /// <summary>该文件所在的页码（第 1 页 = 1）。</summary>
        public int Page { get; private set; }

        /// <summary>
        /// true = 这个文件是 <c>tables\table_NN.csv</c>（一张有线表格的原始格子矩阵，没有规范表头）：
        /// 解析时先在前几行里找「同时含 番号 + 部品名」的表头行，
        /// 找不到（不是部品表，如変更履歴表 / 参照表）就跳过整个文件。
        /// false = 规范清单（<c>01_アッセンブリ図_部品機能情報.csv</c> 等），第 1 行就是表头。
        /// </summary>
        public bool ScanHeader { get; set; }
    }

    /// <summary>一个 PDF 的【CMD 分析】结果。</summary>
    internal sealed class CmdPartAnalysisResult
    {
        public CmdPartAnalysisResult(string drawingNo, IList<PartBasicInfo> parts, IList<string> notes,
            IList<CmdPartSource> sources)
        {
            DrawingNo = drawingNo ?? string.Empty;
            Parts = parts ?? new List<PartBasicInfo>().AsReadOnly();
            Notes = notes ?? new List<string>().AsReadOnly();
            Sources = sources ?? new List<CmdPartSource>().AsReadOnly();
        }

        /// <summary>図番（PDF 文件名去扩展名）。</summary>
        public string DrawingNo { get; private set; }

        /// <summary>提取到的部品基本信息。</summary>
        public IList<PartBasicInfo> Parts { get; private set; }

        /// <summary>分析过程中的提示（读取条数、去重、坐标校验统计等）。</summary>
        public IList<string> Notes { get; private set; }

        /// <summary>本次读取的部品表来源清单（规范清单 / <c>tables\table_NN.csv</c>）。</summary>
        public IList<CmdPartSource> Sources { get; private set; }
    }

    /// <summary>
    /// 【CMD 分析】的核心：<b>不调用 AI</b>，用本工具自己的逻辑把 CadPartSplitter 生成的部品表
    /// （<c>01_アッセンブリ図_部品機能情報.csv</c>（旧名 <c>LT_STEP1.csv</c>）/
    /// <c>01_基本図_部品機能情報.csv</c> / 基本図 用的 <c>tables\table_NN.csv</c>）解析成
    /// 【部品基本信息列表】，再用 <c>xy.txt</c> 的文字坐标交叉校验。
    /// <para>
    /// <b>基本図</b> 的部品表「備考」列写着<b>参照先</b>（如 <c>H310C10004/C10011/C10018</c>）：
    /// 斜线分隔时由 <see cref="SplitReferenceTagRows"/> 拆成多条（前缀补全），
    /// 每条「参照元」= 一个参照先。
    /// </para>
    /// <para>
    /// <b>基本図 的部品表从哪来</b>：CadPartSplitter 只为アッセンブリ図 合成规范清单
    /// <c>01_アッセンブリ図_部品機能情報.csv</c>，基本図 没有对应的清单；但图面上每张「有线表格」
    /// 都逐张落盘到 <c>tables\table_NN.csv</c>，表头同时含「番号」「部品名」的那张就是部品表
    /// （见 <see cref="LocateTableSources"/> / <see cref="FindHeaderRowIndex"/>）。
    /// </para>
    ///
    /// 为什么可以直接读 CSV：
    ///   · <c>01_アッセンブリ図_部品機能情報.csv</c> 就是部品表本体（CadPartSplitter 已把
    ///     「下表参照」按参照表展开，同一番号会变成多条不同部品コード的明细），字段与数据库表一一对应；
    ///   · <c>tables\table_NN.csv</c> 是表格的原始格子矩阵（一格一列、一行一记录，合并单元格的文字在左上角），
    ///     同样保留表头与明细；
    ///   · 表头沿用图纸原表头（列顺序 / 列数不固定，还可能带换行与单位），
    ///     因此这里一律<b>按列名</b>映射，而不是按列号取；
    ///   · 文件编码与 CadPartSplitter 一致：带 BOM 的 UTF-8 + RFC 4180 转义。
    /// </summary>
    internal sealed class CmdPartAnalyzer
    {
        /// <summary>
        /// CadPartSplitter 为下游约定的部品表文件名（アッセンブリ図 的「部品機能情報」）。
        /// </summary>
        public const string LtStep1FileName = "01_アッセンブリ図_部品機能情報.csv";

        /// <summary>
        /// 改名前的旧文件名：老分解结果里可能还留着它，按新名字取不到时兜底用。
        /// </summary>
        public const string LegacyLtStep1FileName = "LT_STEP1.csv";

        /// <summary>
        /// <b>基本図</b> 的部品機能情報 CSV 文件名（与 <see cref="LtStep1FileName"/> 同一套命名规则，
        /// 只是图面分类换成「基本図」）。
        /// <para>
        /// 现在的 CadPartSplitter <b>不生成</b>这个文件（它只为アッセンブリ図 合成规范清单，
        /// 基本図 / 加工図 / 要領図 一律跳过），基本図 的部品表实际在 <see cref="TablesFolderName"/> 下的
        /// <c>table_NN.csv</c> 里（见 <see cref="LocateTableSources"/>）；
        /// 这个文件名只作为「手工准备的清单 / 老版本产物」的兜底
        /// （见 <see cref="LocateSources(string, string, string, string)"/>）。
        /// </para>
        /// </summary>
        public const string BasicStep1FileName = "01_基本図_部品機能情報.csv";

        /// <summary>
        /// <b>基本図</b> 的部品表实际所在位置：CadPartSplitter 把图面上每一张「有线表格」逐张写进
        /// <c>&lt;输出根目录&gt;\&lt;図番&gt;\tables\table_NN.csv</c>
        /// （一格一列、一行一记录，合并单元格的文字写在左上角那一格，划线作废的行已剔除）。
        /// <para>
        /// CadPartSplitter 只为 <b>アッセンブリ図</b> 合成规范清单 <see cref="LtStep1FileName"/>
        /// （见它的 <c>LtStep1Builder</c>：基本図 / 加工図 / 要領図 一律跳过），
        /// 所以基本図 的部品表只能从这些原始表格 CSV 里找：
        /// 表头同时含「番号」「部品名」的那张表就是部品表（与 <c>LtStep1Builder</c> 认主表同一套规则）。
        /// </para>
        /// </summary>
        public const string TablesFolderName = "tables";

        /// <summary>
        /// 从 <c>tables\table_NN.csv</c> 找表头时最多向下扫的行数
        /// （部品表前面可能有「部品表」这种跨列标题行 / 空行，正常第 1 行就是表头）。
        /// </summary>
        private const int HeaderScanRows = 10;

        /// <summary>「番号」列候选名（先完全一致匹配，再退到「包含」匹配）。</summary>
        private static readonly string[] NumberHeaders = { "番号" };

        /// <summary>「部品名」列候选名。</summary>
        private static readonly string[] PartNameHeaders = { "部品名", "部品名称", "品名", "名称" };

        /// <summary>「部品コード」列候选名。</summary>
        private static readonly string[] PartCodeHeaders = { "部品コード", "コード" };

        /// <summary>「部品図番」列候选名。</summary>
        private static readonly string[] PartDrawingNoHeaders = { "部品図番", "部品番号", "図番", "品番" };

        /// <summary>「枠区分」列候选名。</summary>
        private static readonly string[] FrameKindHeaders = { "枠区分", "枠" };

        /// <summary>「員数」列候选名。</summary>
        private static readonly string[] QuantityHeaders = { "員数", "数量", "個数" };

        /// <summary>「基本寸法」列候选名。</summary>
        private static readonly string[] BasicSizeHeaders = { "基本寸法", "寸法" };

        /// <summary>
        /// 「切断寸法」列候选名。
        /// <b>先于「基本寸法」分配列号</b>：不然表头只有「切断寸法」（没有「基本寸法」）时，
        /// 「基本寸法」的「包含『寸法』」兜底会先把这个列抢走，切断寸法 就读不到了。
        /// </summary>
        private static readonly string[] CutSizeHeaders = { "切断寸法", "カット寸法" };

        /// <summary>
        /// 「備考」列候选名（基本図 的部品表：这一列写的是<b>参照先</b>，如 <c>H310C10004/C10011/C10018</c>）。
        /// 没有这一列时（アッセンブリ図 的部品表大多没有）按「没有備考」处理，不拆条。
        /// </summary>
        private static readonly string[] RemarkHeaders = { "備考", "備考欄", "备注" };

        /// <summary>
        /// 「備考」里分隔多个参照先的斜线（半角 <c>/</c> 与全角 <c>／</c>）：
        /// <c>H310C10004/C10011/C10018</c> → 3 条记录，每条「参照元」= 一个図番。
        /// </summary>
        private static readonly char[] ReferenceTagSeparators = { '/', '／' };

        /// <summary>
        /// 在分解输出根目录下找出该 PDF 对应的全部 <c>01_アッセンブリ図_部品機能情報.csv</c>：
        /// <c>&lt;输出根目录&gt;\&lt;図番&gt;\01_アッセンブリ図_部品機能情報.csv</c>（第 1 页），
        /// <c>&lt;输出根目录&gt;\&lt;図番&gt;_P2\01_アッセンブリ図_部品機能情報.csv</c>（第 2 页）…按页码升序。
        /// 目录里只有改名前的 <c>LT_STEP1.csv</c> 时也能读到（见 <see cref="LegacyLtStep1FileName"/>）。
        /// </summary>
        /// <param name="outputDirectory">分解输出根目录（&lt;PDF 文件夹&gt;\AiAppData）。</param>
        /// <param name="stem">図番（PDF 文件名去扩展名）。</param>
        public static List<CmdPartSource> LocateSources(string outputDirectory, string stem)
        {
            return LocateSources(outputDirectory, stem, LtStep1FileName, LegacyLtStep1FileName);
        }

        /// <summary>
        /// 同上，但可以指定部品機能情報 CSV 的文件名（按图面分类取不同的文件名）：
        /// <list type="bullet">
        ///   <item>アッセンブリ図：<see cref="LtStep1FileName"/>（旧名 <see cref="LegacyLtStep1FileName"/> 兜底）；</item>
        ///   <item>基本図：<see cref="BasicStep1FileName"/>（分解结果里没有这个文件名时退回
        ///     <paramref name="fallbackFileName"/>，通常传 <see cref="LtStep1FileName"/>）。</item>
        /// </list>
        /// </summary>
        /// <param name="outputDirectory">分解输出根目录（&lt;PDF 文件夹&gt;\AiAppData）。</param>
        /// <param name="stem">図番（PDF 文件名去扩展名）。</param>
        /// <param name="fileName">要找的部品機能情報 CSV 文件名（如 <see cref="BasicStep1FileName"/>）。</param>
        /// <param name="fallbackFileName">第一个文件名找不到时再找的文件名（可为 <c>null</c>）。</param>
        public static List<CmdPartSource> LocateSources(string outputDirectory, string stem,
            string fileName, string fallbackFileName)
        {
            List<CmdPartSource> sources = new List<CmdPartSource>();

            if (string.IsNullOrWhiteSpace(outputDirectory) || string.IsNullOrWhiteSpace(stem) ||
                !Directory.Exists(outputDirectory))
            {
                return sources;
            }

            string drawingNo = stem.Trim();

            // 第 1 页：<根目录>\<図番>\01_アッセンブリ図_部品機能情報.csv（基本図 时是 01_基本図_…）
            AddSource(sources, Path.Combine(outputDirectory, drawingNo), 1, fileName, fallbackFileName);

            // 第 2 页起：<根目录>\<図番>_P2\01_アッセンブリ図_部品機能情報.csv（CadPartSplitter 逐页分割时的命名规则）
            string[] folders;

            try
            {
                folders = Directory.GetDirectories(outputDirectory, drawingNo + "_P*");
            }
            catch (IOException)
            {
                return sources;
            }
            catch (UnauthorizedAccessException)
            {
                return sources;
            }

            // 按页码排序（_P10 要排在 _P9 之后，字符串排序不够用）
            List<KeyValuePair<int, string>> pageFolders = new List<KeyValuePair<int, string>>();

            foreach (string folder in folders)
            {
                int page = ParsePageSuffix(Path.GetFileName(folder), drawingNo);

                if (page > 0)
                {
                    pageFolders.Add(new KeyValuePair<int, string>(page, folder));
                }
            }

            pageFolders.Sort(delegate(KeyValuePair<int, string> left, KeyValuePair<int, string> right)
            {
                return left.Key.CompareTo(right.Key);
            });

            foreach (KeyValuePair<int, string> pair in pageFolders)
            {
                AddSource(sources, pair.Value, pair.Key, fileName, fallbackFileName);
            }

            return sources;
        }

        /// <summary>
        /// <b>基本図</b> 专用：在分解输出根目录下找出该 PDF 各页的
        /// <c>tables\table_NN.csv</c>（CadPartSplitter 写出的有线表格原始内容）：
        /// <c>&lt;输出根目录&gt;\&lt;図番&gt;\tables\table_01.csv</c>（第 1 页），
        /// <c>&lt;输出根目录&gt;\&lt;図番&gt;_P2\tables\table_01.csv</c>（第 2 页）… 按页码 + 文件名升序。
        /// <para>
        /// 返回的每一项 <see cref="CmdPartSource.ScanHeader"/> = true：一张表格 CSV 不一定是部品表，
        /// 解析时先找「同时含 番号 + 部品名」的表头行，不是部品表的文件自动跳过
        /// （见 <see cref="Analyze"/>）。
        /// </para>
        /// <para>
        /// 没有 <c>tables</c> 目录（没跑过分割 / 用了 <c>--no-tables</c>）时返回空列表，
        /// 由调用方退回规范清单（<see cref="BasicStep1FileName"/> / <see cref="LtStep1FileName"/>）。
        /// </para>
        /// </summary>
        /// <param name="outputDirectory">分解输出根目录（&lt;PDF 文件夹&gt;\AiAppData）。</param>
        /// <param name="stem">図番（PDF 文件名去扩展名）。</param>
        public static List<CmdPartSource> LocateTableSources(string outputDirectory, string stem)
        {
            List<CmdPartSource> sources = new List<CmdPartSource>();

            if (string.IsNullOrWhiteSpace(outputDirectory) || string.IsNullOrWhiteSpace(stem) ||
                !Directory.Exists(outputDirectory))
            {
                return sources;
            }

            string drawingNo = stem.Trim();

            // 第 1 页：<根目录>\<図番>\tables\table_NN.csv
            AddTableSources(sources, Path.Combine(outputDirectory, drawingNo), 1);

            // 第 2 页起：<根目录>\<図番>_P2\tables\table_NN.csv
            string[] folders;

            try
            {
                folders = Directory.GetDirectories(outputDirectory, drawingNo + "_P*");
            }
            catch (IOException)
            {
                return sources;
            }
            catch (UnauthorizedAccessException)
            {
                return sources;
            }

            List<KeyValuePair<int, string>> pageFolders = new List<KeyValuePair<int, string>>();

            foreach (string folder in folders)
            {
                int page = ParsePageSuffix(Path.GetFileName(folder), drawingNo);

                if (page > 0)
                {
                    pageFolders.Add(new KeyValuePair<int, string>(page, folder));
                }
            }

            pageFolders.Sort(delegate(KeyValuePair<int, string> left, KeyValuePair<int, string> right)
            {
                return left.Key.CompareTo(right.Key);
            });

            foreach (KeyValuePair<int, string> pair in pageFolders)
            {
                AddTableSources(sources, pair.Value, pair.Key);
            }

            return sources;
        }

        /// <summary>
        /// 把一页目录下 <c>tables\*.csv</c> 全部加成 <see cref="CmdPartSource"/>（按文件名升序 =
        /// 图纸上从上到下的顺序，<c>table_01</c> … <c>table_10</c> 已补零）。
        /// 目录不存在 / 读不到时什么都不加（不抛异常）。
        /// </summary>
        private static void AddTableSources(List<CmdPartSource> sources, string drawingDirectory, int page)
        {
            string tablesDirectory = Path.Combine(drawingDirectory, TablesFolderName);

            if (!Directory.Exists(tablesDirectory))
            {
                return;
            }

            string[] files;

            try
            {
                files = Directory.GetFiles(tablesDirectory, "*.csv");
            }
            catch (IOException)
            {
                return;
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            foreach (string file in files)
            {
                sources.Add(new CmdPartSource(file, page) { ScanHeader = true });
            }
        }

        /// <summary>
        /// 解析一份 PDF 的全部 <paramref name="sources"/>，返回部品基本信息列表（含坐标校验结果）。
        /// </summary>
        /// <param name="pdfFilePath">PDF 完整路径（取図番、写入来源）。</param>
        /// <param name="sources">该 PDF 的部品表来源清单（规范清单或 <c>tables\table_NN.csv</c>，
        /// 见 <see cref="LocateSources(string, string)"/> / <see cref="LocateTableSources"/>）。</param>
        /// <param name="xyFilePath">xy.txt 的完整路径；不存在时跳过坐标校验。</param>
        public CmdPartAnalysisResult Analyze(string pdfFilePath, IList<CmdPartSource> sources, string xyFilePath)
        {
            return Analyze(pdfFilePath, sources, xyFilePath, PartSourceKind.CmdAssembly,
                PartSourceTag.CmdAssembly);
        }

        /// <summary>
        /// 同上，但可以指定「数据来源」/「来源标识」（基本図 传
        /// <see cref="PartSourceKind.CmdBasic"/> / <see cref="PartSourceTag.CmdBasic"/>）。
        /// <para>
        /// <b>「備考」列</b>原样写进每行的「备注」（<see cref="PartBasicInfo.Remark"/>），
        /// 同时留一份原始值 <see cref="PartBasicInfo.RawRemark"/>；
        /// 基本図 的行按「備考」拆条由调用方在部材名算好之后再做
        /// （见 <see cref="SplitReferenceTagRows"/>）。
        /// </para>
        /// </summary>
        /// <param name="pdfFilePath">PDF 完整路径（取図番、写入来源）。</param>
        /// <param name="sources">该 PDF 的部品表来源清单（规范清单或 <c>tables\table_NN.csv</c>，
        /// 见 <see cref="LocateSources(string, string, string, string)"/> / <see cref="LocateTableSources"/>）。</param>
        /// <param name="xyFilePath">xy.txt 的完整路径；不存在时跳过坐标校验。</param>
        /// <param name="sourceKind">「数据来源」值（<see cref="PartSourceKind"/>）。</param>
        /// <param name="sourceTag">「来源标识」值（<see cref="PartSourceTag"/>）。</param>
        public CmdPartAnalysisResult Analyze(string pdfFilePath, IList<CmdPartSource> sources, string xyFilePath,
            string sourceKind, string sourceTag)
        {
            if (sources == null || sources.Count == 0)
            {
                throw new ArgumentException("没有可读取的部品表文件（" + LtStep1FileName + " / " +
                    TablesFolderName + "\\table_*.csv）。", nameof(sources));
            }

            string drawingNo = string.IsNullOrWhiteSpace(pdfFilePath)
                ? string.Empty
                : Path.GetFileNameWithoutExtension(pdfFilePath);

            List<string> notes = new List<string>();
            List<PartBasicInfo> parts = new List<PartBasicInfo>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            int duplicateCount = 0;
            int unparsedNumberCount = 0;

            foreach (CmdPartSource source in sources)
            {
                // 规范清单（01_…csv）用所在目录名（第 2 页起是 <図番>_P2）；
                // 原始表格 CSV（tables\table_NN.csv）用文件名 —— 同一页里有多张表，目录名都是 tables 分不开
                string label = source.ScanHeader
                    ? Path.GetFileName(source.FilePath)
                    : Path.GetFileName(Path.GetDirectoryName(source.FilePath));
                List<string[]> rows;

                try
                {
                    rows = ReadCsv(source.FilePath);
                }
                catch (Exception ex)
                {
                    notes.Add(label + "：读取失败（" + ex.GetType().Name + "：" + ex.Message + "），已跳过");

                    continue;
                }

                if (rows.Count == 0)
                {
                    notes.Add(label + "：文件为空，已跳过");

                    continue;
                }

                // tables\table_NN.csv 是一张表格的原始格子矩阵：先找表头行（同时含 番号 + 部品名），
                // 找不到说明这张表不是部品表（変更履歴表 / 見込み表 …），整个文件跳过
                int headerRowIndex = source.ScanHeader ? FindHeaderRowIndex(rows) : 0;

                if (headerRowIndex < 0)
                {
                    notes.Add(label + "：表头里没有「番号 + 部品名」，不是部品表，已跳过");

                    continue;
                }

                string[] header = rows[headerRowIndex];
                Dictionary<string, int> columns = ResolveColumns(header);

                int numberCol = Column(columns, "番号");
                int nameCol = Column(columns, "部品名");
                int codeCol = Column(columns, "部品コード");
                int drawingNoCol = Column(columns, "部品図番");
                int frameCol = Column(columns, "枠区分");
                int quantityCol = Column(columns, "員数");
                int basicSizeCol = Column(columns, "基本寸法");
                int cutSizeCol = Column(columns, "切断寸法");
                int remarkCol = Column(columns, "備考");

                if (nameCol < 0 && codeCol < 0)
                {
                    notes.Add(label + "：表头没有「部品名 / 部品コード」列，已跳过（表头：" +
                        JoinHeader(header) + "）");

                    continue;
                }

                int rowCount = 0;

                for (int r = headerRowIndex + 1; r < rows.Count; r++)
                {
                    string[] row = rows[r];

                    if (IsEmptyRow(row))
                    {
                        continue;
                    }

                    string numberText = Cell(row, numberCol);

                    // 表头重复出现（分页 / 合并单元格）时跳过这一行
                    if (Normalize(numberText).IndexOf("番号", StringComparison.Ordinal) >= 0)
                    {
                        continue;
                    }

                    string partName = Cell(row, nameCol);
                    string partCode = Cell(row, codeCol);
                    string partDrawingNo = Cell(row, drawingNoCol);

                    if (partName.Length == 0 && partCode.Length == 0 && partDrawingNo.Length == 0)
                    {
                        continue;
                    }

                    int number;

                    if (!TryParseNumber(numberText, out number))
                    {
                        number = rowCount + 1;
                        unparsedNumberCount++;
                    }

                    if (number <= 0)
                    {
                        number = rowCount + 1;
                    }

                    // 同页 / 同番号 / 同部品コード 视为同一行（「下表参照」展开后仍完全相同的情况）；
                    // tables\table_NN.csv 还要带上表名：同一页可能有两张部品表（左右分栏），
                    // 番号 各自从 1 开始，只按 番号 去重会把第 2 张表的第 1 行吃掉
                    string key = source.ScanHeader
                        ? string.Format(CultureInfo.InvariantCulture, "{0}#{1}#{2}#{3}",
                            source.Page, label, number, partCode)
                        : string.Format(CultureInfo.InvariantCulture, "{0}#{1}#{2}",
                            source.Page, number, partCode);

                    if (!seen.Add(key))
                    {
                        duplicateCount++;

                        continue;
                    }

                    // 「切断寸法」没有值的行在图纸表格里写的是「-」（不是空单元格）：
                    // 这里按「没有值」转成空字符串，部品基本情報一覧 里就只显示真的写了切断寸法 的行
                    PartBasicInfo part = new PartBasicInfo(drawingNo, source.Page, number, partName,
                        partDrawingNo, Cell(row, frameCol), Cell(row, quantityCol),
                        Cell(row, basicSizeCol), NormalizeCutSize(Cell(row, cutSizeCol)), partCode);

                    part.SourceKind = sourceKind ?? string.Empty;
                    // 基本図：这个属性要存「備考」的参照先（拆条时赋值，见 SplitReferenceTagRows），
                    // 不能先放来源简称「基本図」—— 否则没有備考 的行会把简称写进「参照元」
                    part.SourceTag = string.Equals(sourceKind, PartSourceKind.CmdBasic, StringComparison.Ordinal)
                        ? string.Empty
                        : (sourceTag ?? string.Empty);
                    part.SourceFile = source.FilePath;
                    part.PdfFile = pdfFilePath ?? string.Empty;
                    // 「備考」原样留在「备注」列（基本図 的「参照先」就在这一列，
                    // 拆条由调用方在部材名算好之后再做，见 SplitReferenceTagRows）；
                    // 同时留一份原始值：坐标校验不符时 Remark 会追加校验明细，
                    // 拆条只认 RawRemark，避免参照先被校验文字破坏
                    part.Remark = Cell(row, remarkCol);
                    part.RawRemark = part.Remark;

                    parts.Add(part);
                    rowCount++;
                }

                notes.Add(string.Format("{0}（第 {1} 页）：读取 {2} 条", label, source.Page, rowCount));

                if (numberCol < 0)
                {
                    notes.Add(label + "：表头没有「番号」列，番号按出现顺序赋值");
                }
            }

            if (unparsedNumberCount > 0)
            {
                notes.Add(string.Format("「番号」无法解析 {0} 条，已按出现顺序补齐", unparsedNumberCount));
            }

            if (duplicateCount > 0)
            {
                notes.Add(string.Format("已去掉重复行 {0} 条（同页 / 同番号 / 同部品コード）", duplicateCount));
            }

            if (parts.Count > 0)
            {
                XyCoordinateIndex coordinates = PartCoordinateVerifier.LoadOrNull(xyFilePath, notes);

                if (coordinates != null)
                {
                    PartCoordinateVerifier.Verify(parts, coordinates, notes);
                }
            }

            return new CmdPartAnalysisResult(drawingNo, parts.AsReadOnly(),
                new List<string>(notes).AsReadOnly(), new List<CmdPartSource>(sources).AsReadOnly());
        }

        /// <summary>
        /// 在 <c>tables\table_NN.csv</c>（一张表格的原始格子矩阵）里找表头行：
        /// 前 <see cref="HeaderScanRows"/> 行里<b>第一行</b>能同时认出「番号」与「部品名」列的就是部品表的表头
        /// （与 CadPartSplitter 的 <c>LtStep1Builder</c> 认主表同一套规则）。
        /// 找不到返回 -1 —— 这张表不是部品表（変更履歴表 / 見込み表 / 表題欄残片 …），整张跳过。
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
                Dictionary<string, int> columns = ResolveColumns(rows[r]);

                if (Column(columns, "番号") >= 0 && Column(columns, "部品名") >= 0)
                {
                    return r;
                }
            }

            return -1;
        }

        /// <summary>
        /// 按「備考」里的参照先拆条时追加到备注里的标记（拆出来的第 2 条起带这个标记，
        /// 便于核对；已经带这个标记的行不再拆一次）。
        /// </summary>
        public const string RemarkReferenceSplitPrefix = "参照先分割：";

        /// <summary>
        /// <b>基本図</b> 的行：把部品表「備考」里用斜线分隔的<b>参照先</b>拆成多条
        /// （1 行 → N 条），每条「参照元」= 一个参照先；
        /// <b>只有 1 个参照先时不拆条</b>，直接把该值写进「参照元」。
        /// <para>
        /// 解析用的是 <see cref="PartBasicInfo.RawRemark"/>（读表时的原始備考），
        /// 不是可能已被坐标校验追加了明细的 <see cref="PartBasicInfo.Remark"/> ——
        /// 否则校验不符的行会因备注里多了「部品名「…」坐标未找到」而拆不出参照先。
        /// </para>
        /// <para>
        /// <b>拆条规则</b>（与 <see cref="CmdCalloutPartSplitter"/> 同一套编号方式）：
        /// 第 1 条沿用原「番号」，其余接在<b>全图最大番号之后</b>连续编号 ——
        /// 唯一索引是 図番 + 页码 + 番号 + 部品コード，不会冲突；
        /// 其余各列（部品名 / 部材名 / 区分 / 数量 / 切断寸法 / 部品コード / 部品図番 /
        /// 基本寸法 / 校验状态）原样复制。
        /// </para>
        /// <para>
        /// <b>参照先的前缀补全</b>（见 <see cref="TrySplitReferenceTags"/>）：
        /// <c>H310C10004/C10011/C10018</c> → <c>H310C10004</c> / <c>H310C10011</c> / <c>H310C10018</c>
        /// —— 后两个为了简化把开头的 <c>H310</c> 省略了，按第 1 个完整図番的前缀补回来。
        /// </para>
        /// <para>
        /// 调用时机：<b>部材名算好之后</b>（<c>CmdPartAnalysisService.ApplyMemberNames</c> 之后）——
        /// 拆出来的行直接复制原行的部材名 / 校验状态，不再按新番号去 <c>parts_info.json</c> 查
        /// （新番号在图纸上没有圈号）。
        /// </para>
        /// </summary>
        /// <param name="parts">该図番的全部部品明细（<see cref="Analyze"/> 的结果，可修改其中对象的属性）。</param>
        /// <param name="splitGroupCount">实际拆条的部品行数（1 行 → 多条）。</param>
        /// <param name="addedRowCount">因拆条新增的行数（= 拆后的条数 - 原行数）。</param>
        /// <returns>拆条后的全部行（顺序：原表顺序，拆出来的行紧跟在该行后面）。</returns>
        public static List<PartBasicInfo> SplitReferenceTagRows(IList<PartBasicInfo> parts,
            out int splitGroupCount, out int addedRowCount)
        {
            splitGroupCount = 0;
            addedRowCount = 0;

            List<PartBasicInfo> rows = new List<PartBasicInfo>();

            if (parts == null || parts.Count == 0)
            {
                return rows;
            }

            // 新番号 = 全图最大番号 + 1（边拆边递增）：同一张图的其它行不会和它重号
            int nextNumber = 1;

            foreach (PartBasicInfo part in parts)
            {
                if (part != null && part.Number >= nextNumber)
                {
                    nextNumber = part.Number + 1;
                }
            }

            foreach (PartBasicInfo part in parts)
            {
                if (part == null)
                {
                    continue;
                }

                List<string> referenceTags;

                // 1 段参照先（没有斜线）不拆条，但同样要写进「参照元」；
                // 2 段以上才走下面的拆条。
                // 解析用原始「備考」：Remark 可能已被坐标校验追加了明细（见 ResolveReferenceRemark）。
                if (!TryResolveReferenceTags(ResolveReferenceRemark(part), out referenceTags))
                {
                    rows.Add(part);
                    continue;
                }

                if (referenceTags.Count == 1)
                {
                    part.SourceTag = referenceTags[0];
                    rows.Add(part);
                    continue;
                }

                for (int index = 0; index < referenceTags.Count; index++)
                {
                    if (index == 0)
                    {
                        // 第 1 条沿用原行（原番号 / 原备注），只把「参照元」换成第 1 个参照先
                        part.SourceTag = referenceTags[0];
                        rows.Add(part);
                        continue;
                    }

                    PartBasicInfo clone = new PartBasicInfo(part.DrawingNo, part.Page, nextNumber++,
                        part.PartName, part.PartDrawingNo, part.FrameKind, part.Quantity,
                        part.BasicSize, part.CutSize, part.PartCode);

                    clone.SourceKind = part.SourceKind;
                    clone.SourceTag = referenceTags[index];
                    clone.SourceFile = part.SourceFile;
                    clone.PdfFile = part.PdfFile;
                    // 部材名 / 校验状态 / 特注 等直接复制原行（部材名不再走置换：原行已经是置换后的值）
                    clone.SetMemberNameFromStore(part.MemberName);
                    clone.VerifyStatus = part.VerifyStatus;
                    clone.SpecialNote = part.SpecialNote;
                    // 备注：原備考（含坐标校验明细）+ 标记（哪一条对应哪个参照先，便于核对）
                    clone.Remark = part.Remark + "；" + RemarkReferenceSplitPrefix + referenceTags[index];
                    // 已经拆过的行不再保留原始備考：备注里已有「参照先分割：」标记，
                    // 拆条逻辑会先看标记，不会重复拆
                    clone.RawRemark = string.Empty;

                    rows.Add(clone);
                }

                splitGroupCount++;
                addedRowCount += referenceTags.Count - 1;
            }

            return rows;
        }

        /// <summary>
        /// 基本図：把「図紙上画了 2 件、但部品表只写一个总称」的<b>框</b>部品行拆成
        /// <b>右 / 左</b>（縦材）或 <b>上 / 下</b>（横材）两行（<b>不调用 AI</b>、不写文件）。
        ///
        /// <para>
        /// <b>什么时候拆</b>：下面 3 条同时成立才拆 ——
        /// <list type="number">
        ///   <item><b>框部品</b>：部品名 里有「枠」（<c>縦枠</c> / <c>縦枠_TN</c> / <c>上枠</c> / <c>薄下枠</c> …）。
        ///         <b>五金件（ｼﾞｮｲﾝﾄ金具 / 戸当り / 樹脂つば / ﾈｼﾞ / ﾗﾍﾞﾙ / ﾚｰﾙ …）绝对不拆</b>
        ///         —— 见 <see cref="IsFramePartName"/>；</item>
        ///   <item><b>図紙上画了 2 件</b>：部品表「員数」列的件数 = <b>2</b>。
        ///         「員数」写的是 <c>A</c>〜<c>E</c> 这种类型代号时，先由
        ///         <see cref="BasicTypeQuantityTable"/> 按「タイプ名」員数表 换成实际件数
        ///         （<c>C</c> → 2 件 / <c>A</c> → 1 件）；1 件・3 件以上・件数不明 → 不拆；</item>
        ///   <item><b>方向能定</b>：部品名 里有「縦」→ 右 / 左、有「横」→ 上 / 下
        ///         （どちらも無い框は方向が決まらないので不拆）。</item>
        /// </list>
        /// 例（H310A20009）：<c>縦枠</c> 員数 <c>C</c> = 2 → <c>右縦枠</c> + <c>左縦枠</c>、
        /// <c>縦枠_TN</c> 員数 <c>D</c> = 2 → <c>右縦枠_TN</c> + <c>左縦枠_TN</c>。
        /// </para>
        ///
        /// <para>
        /// <b>不拆的例子</b>（員数 が 2 でも框でなければ・框でも 1 件なら拆らない）：
        /// <list type="bullet">
        ///   <item><c>上枠</c> 員数 1 / <c>薄下枠</c> 員数 <c>A</c> = 1 → 図紙に 1 件しか無いので不拆；</item>
        ///   <item><c>戸当り</c> 員数 4 → 1 行 4 件（左右 2 件ずつではない）ので不拆；</item>
        ///   <item><c>樹脂つば</c> 員数 <c>E</c> = 2 / <c>下レール</c> 員数 <c>E</c> = 2
        ///         → 件数は 2 だが<b>框ではない</b>（五金件・レール）ので不拆。</item>
        /// </list>
        /// </para>
        ///
        /// <para>
        /// <b>拆出来的行</b>：<b>部品名 / 部材名都加同一个位置前缀</b>（与
        /// <see cref="CmdCalloutPartSplitter"/> 的圈号拆条一致，<c>縦枠</c> → <c>右縦枠</c> / <c>左縦枠</c>）。
        /// 部材部品マスタ 里有 <c>右縦枠</c> / <c>左縦枠</c> 这种登记时用マスタ 的写法
        /// （见 <see cref="TryResolvePositionNames"/>），没有时直接用「位置 + 部品名」。
        /// 其它列（員数 / 基本寸法 / 切断寸法 / 部品図番 / 部品コード / 参照元 / 校验状态 …）原样复制。
        /// 第 1 条（右 / 上）沿用原「番号」，第 2 条（左 / 下）接在该図番最大番号之后连续编号。
        /// 备注追加 <c>位置：右</c> / <c>位置：左</c>；原始備考清空，避免后续参照先拆条再拆一次。
        /// </para>
        ///
        /// <para>
        /// <b>调用时机</b>：基本図 的部材名算好之后、<see cref="SplitReferenceTagRows"/> 之后 ——
        /// 先按参照先拆条，再把每一条按左右拆开，最终一行 = 一个「参照先 × 左右」。
        /// 拆出来的行不再按新番号去 <c>parts_info.json</c> 查（新番号在图纸上没有圈号）。
        /// </para>
        /// </summary>
        /// <param name="parts">该図番的全部部品明细（<see cref="Analyze"/> 的结果，可修改其中对象的属性）。</param>
        /// <param name="catalog">部材部品マスタ（<see cref="MemberPartCatalogLoader.LoadFor"/> 的结果；
        /// 只用来决定拆出来的写法，可为 <c>null</c>）。</param>
        /// <param name="quantityTable">该図番 的タイプ名 員数表（<see cref="BasicTypeQuantityTable.LoadFor"/> 的结果；
        /// 拆不拆只看它算出来的件数，读不到时任何行都不拆）。</param>
        /// <param name="splitGroupCount">实际拆条的部品行数（1 行 → 2 条）。</param>
        /// <param name="addedRowCount">因拆条新增的行数（= 拆后的条数 - 原行数）。</param>
        /// <returns>拆条后的全部行（顺序：原表顺序，拆出来的第 2 行紧跟在该行第 1 行后面）。</returns>
        public static List<PartBasicInfo> SplitLeftRightMemberRows(IList<PartBasicInfo> parts,
            MemberPartCatalog catalog, BasicTypeQuantityTable quantityTable,
            out int splitGroupCount, out int addedRowCount)
        {
            splitGroupCount = 0;
            addedRowCount = 0;

            List<PartBasicInfo> rows = new List<PartBasicInfo>();

            if (parts == null || parts.Count == 0)
            {
                return rows;
            }

            // 新番号 = 全图最大番号 + 1（边拆边递增）：同一张图的其它行不会和它重号
            int nextNumber = 1;

            foreach (PartBasicInfo part in parts)
            {
                if (part != null && part.Number >= nextNumber)
                {
                    nextNumber = part.Number + 1;
                }
            }

            foreach (PartBasicInfo part in parts)
            {
                if (part == null)
                {
                    continue;
                }

                // 1) 框部品だけが対象：五金件（ｼﾞｮｲﾝﾄ金具 / 戸当り / 樹脂つば / ﾈｼﾞ / ﾗﾍﾞﾙ …）は絶対に拆らない
                if (!IsFramePartName(part.PartName))
                {
                    rows.Add(part);
                    continue;
                }

                // 2) 已经按位置拆过的行（备注里带「位置：」/ 部品名 已是 右縦枠 …）不再拆一次，避免前缀叠加
                if (IsAlreadyPositionSplit(part))
                {
                    rows.Add(part);
                    continue;
                }

                // 3) 割る方向：縦材 → 右 / 左、横材 → 上 / 下（どちらでも無い框は方向が決まらない）
                string firstPosition;
                string secondPosition;

                if (!TryResolveSplitPositions(part.PartName, out firstPosition, out secondPosition))
                {
                    rows.Add(part);
                    continue;
                }

                // 4) 図紙に 2 件画いてあるときだけ拆る：
                //    部品表「員数」= C 等の类型代号 → タイプ名員数表 で件数に直す。
                //    1 件（上枠 / 薄下枠）/ 4 件（戸当り）/ 件数不明（表が読めない）→ 1 行のまま
                int? pieceCount = quantityTable == null
                    ? null
                    : quantityTable.ResolvePieceCount(part.Page, part.Quantity);

                if (!pieceCount.HasValue || pieceCount.Value != 2)
                {
                    rows.Add(part);
                    continue;
                }

                string firstMemberName;
                string firstPartName;
                string secondMemberName;
                string secondPartName;

                TryResolvePositionNames(catalog, part.PartName, firstPosition,
                    out firstMemberName, out firstPartName);
                TryResolvePositionNames(catalog, part.PartName, secondPosition,
                    out secondMemberName, out secondPartName);

                // 第 1 条（右 / 上）沿用原番号，第 2 条（左 / 下）接在该図番最大番号之后
                rows.Add(CloneWithPosition(part, part.Number, firstPartName, firstMemberName, firstPosition));
                rows.Add(CloneWithPosition(part, nextNumber++, secondPartName, secondMemberName, secondPosition));

                splitGroupCount++;
                addedRowCount++;
            }

            return rows;
        }

        /// <summary>框部品 の判定に使う文字：部品名 にこれが入っていれば框（<c>縦枠</c> / <c>上枠</c> / <c>薄下枠</c> …）。</summary>
        private const string FramePartNameKeyword = "枠";

        /// <summary>
        /// <b>框ではない</b>部品を見分けるキーワード（NFKC 归一化して比較するので半角カナ / 全角カナ どちらでも当たる）：
        /// 五金件 / ﾈｼﾞ / ﾗﾍﾞﾙ / ﾚｰﾙ / 戸当り / 樹脂 / ｽﾍﾟｰｻｰ … は
        /// 部品名 に「枠」が入っていても拆らない。
        /// </summary>
        private static readonly string[] NonFramePartKeywords =
        {
            "金具", "ﾈｼﾞ", "ねじ", "ﾅｯﾄ", "ﾗﾍﾞﾙ", "ﾃｰﾌﾟ", "ｽﾍﾟｰｻｰ", "ﾋﾟｰｽ", "ｶﾊﾞｰ", "ｾｯﾄ",
            "ﾚｰﾙ", "戸当り", "戸当たり", "樹脂", "取説", "ﾁﾗｼ", "ﾓﾍｱ", "ｽﾄﾗｲｶ", "ﾌﾞﾚｰｷ",
            "ﾋﾞｽ", "ﾜｯｼｬｰ", "座金", "ﾎﾞﾙﾄ", "ﾀｯﾋﾟﾝ", "ｱﾝｶｰ",
        };

        /// <summary>
        /// 部品名 が<b>框部品</b>かどうか：部品名 に「枠」が入っていて、
        /// <see cref="NonFramePartKeywords"/> のどれも入っていないこと。
        /// 例：<c>縦枠</c> / <c>縦枠_TN</c> / <c>上枠</c> / <c>薄下枠【ツバ無】</c> → <c>true</c>；
        /// <c>戸当り</c> / <c>樹脂つば</c> / <c>上レール</c> / <c>ｼﾞｮｲﾝﾄ金具</c> → <c>false</c>。
        /// </summary>
        private static bool IsFramePartName(string partName)
        {
            string key = MemberPartCatalogLoader.NormalizeKey(partName);

            if (key.Length == 0 || key.IndexOf(FramePartNameKeyword, StringComparison.Ordinal) < 0)
            {
                return false;
            }

            foreach (string keyword in NonFramePartKeywords)
            {
                string keywordKey = MemberPartCatalogLoader.NormalizeKey(keyword);

                if (keywordKey.Length > 0 && key.IndexOf(keywordKey, StringComparison.Ordinal) >= 0)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>縦材 を拆ったときの第 1 条の位置（右）。</summary>
        private const string SplitPositionRight = "右";

        /// <summary>縦材 を拆ったときの第 2 条の位置（左）。</summary>
        private const string SplitPositionLeft = "左";

        /// <summary>横材 を拆ったときの第 1 条の位置（上）。</summary>
        private const string SplitPositionTop = "上";

        /// <summary>横材 を拆ったときの第 2 条の位置（下）。</summary>
        private const string SplitPositionBottom = "下";

        /// <summary>
        /// 拆条的方向：部品名 に「縦」→ 右 / 左、「横」→ 上 / 下。
        /// どちらも無い框（<c>上枠</c> / <c>下枠</c> 等、既に向きが決まっている部品）は <c>false</c>。
        /// </summary>
        private static bool TryResolveSplitPositions(string partName, out string firstPosition,
            out string secondPosition)
        {
            firstPosition = string.Empty;
            secondPosition = string.Empty;

            string key = MemberPartCatalogLoader.NormalizeKey(partName);

            if (key.Length == 0)
            {
                return false;
            }

            if (key.IndexOf("縦", StringComparison.Ordinal) >= 0)
            {
                firstPosition = SplitPositionRight;
                secondPosition = SplitPositionLeft;

                return true;
            }

            if (key.IndexOf("横", StringComparison.Ordinal) >= 0)
            {
                firstPosition = SplitPositionTop;
                secondPosition = SplitPositionBottom;

                return true;
            }

            return false;
        }

        /// <summary>
        /// 拆出来的行要写的「部材名 / 部品名」：部材部品マスタ に <c>右縦枠</c> / <c>左縦枠</c> 这种
        /// 「位置 + 部品名」の部材名 があり、それが<b>その部材の主部品</b>として登録されているときは
        /// マスタ の書き方を使う（表記ゆれを吸収）。登録が無いときは「位置 + 部品名」をそのまま使う。
        /// </summary>
        /// <param name="catalog">部材部品マスタ（<c>null</c> 可）。</param>
        /// <param name="partName">元の部品名（例：<c>縦枠</c>）。</param>
        /// <param name="position">位置（<c>右</c> / <c>左</c> / <c>上</c> / <c>下</c>）。</param>
        /// <param name="memberName">拆出来的部材名。</param>
        /// <param name="positionedPartName">拆出来的部品名。</param>
        /// <returns>参数不足（部品名 / 位置为空）时返回 <c>false</c>。</returns>
        private static bool TryResolvePositionNames(MemberPartCatalog catalog, string partName,
            string position, out string memberName, out string positionedPartName)
        {
            memberName = string.Empty;
            positionedPartName = string.Empty;

            string trimmed = (partName ?? string.Empty).Trim();

            if (trimmed.Length == 0 || string.IsNullOrEmpty(position))
            {
                return false;
            }

            string candidate = position + trimmed;

            if (catalog != null && !catalog.IsEmpty)
            {
                string catalogMemberName;
                string catalogPartName;

                if (catalog.TryGetMemberName(candidate, out catalogMemberName) &&
                    TryGetPartName(catalog, catalogMemberName, candidate, out catalogPartName))
                {
                    memberName = catalogMemberName;
                    positionedPartName = catalogPartName;

                    return true;
                }
            }

            // マスタ に登録が無い / 読めない：位置 + 部品名 をそのまま使う（縦枠 → 右縦枠 / 左縦枠）
            memberName = candidate;
            positionedPartName = candidate;

            return true;
        }

        /// <summary>
        /// 在部材名 下面找部品名（归一化比较）；找到时 <paramref name="actualPartName"/> 返回マスタ里的写法。
        /// </summary>
        private static bool TryGetPartName(MemberPartCatalog catalog, string memberName,
            string expectedPartName, out string actualPartName)
        {
            actualPartName = string.Empty;

            if (catalog == null || string.IsNullOrWhiteSpace(memberName) ||
                string.IsNullOrWhiteSpace(expectedPartName))
            {
                return false;
            }

            string expectedKey = MemberPartCatalogLoader.NormalizeKey(expectedPartName);

            if (expectedKey.Length == 0)
            {
                return false;
            }

            foreach (string partName in catalog.GetPartNames(memberName))
            {
                if (string.Equals(MemberPartCatalogLoader.NormalizeKey(partName), expectedKey,
                    StringComparison.Ordinal))
                {
                    actualPartName = partName;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 该行是否已经按位置拆过，重复执行时不再拆一次（避免部品名 / 部材名的前缀叠加）：
        /// <b>备注里已有「位置：」</b>（拆条时写进去的）或
        /// <b>部品名 开头已经是位置（<c>右縦枠</c> / <c>左縦枠</c> / <c>上横枠</c> …）</b> 时算已拆过。
        /// </summary>
        private static bool IsAlreadyPositionSplit(PartBasicInfo part)
        {
            if (part == null)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(part.Remark) &&
                part.Remark.IndexOf(CmdCalloutPartSplitter.RemarkPositionPrefix,
                    StringComparison.Ordinal) >= 0)
            {
                return true;
            }

            string key = MemberPartCatalogLoader.NormalizeKey(part.PartName);

            return key.Length > 0 && Array.IndexOf(PositionPrefixChars, key[0]) >= 0;
        }

        /// <summary>部品名 の先頭に付いていると「もう位置で分かれている」と見なす文字。</summary>
        private static readonly char[] PositionPrefixChars = { '右', '左', '上', '下' };

        /// <summary>
        /// 复制一行并换掉「番号 / 部品名 / 部材名 / 备注」——
        /// <see cref="PartBasicInfo"/> 的部品名只有构造函数能设，所以拆条时必须重建对象。
        /// 部材名 走 <see cref="PartBasicInfo.MemberName"/> 的 setter（先加位置前缀再置换一次，
        /// 与 <see cref="CmdCalloutPartSplitter"/> 的圈号拆条一致）。
        /// </summary>
        private static PartBasicInfo CloneWithPosition(PartBasicInfo source, int number, string partName,
            string memberName, string position)
        {
            PartBasicInfo clone = new PartBasicInfo(source.DrawingNo, source.Page, number, partName,
                source.PartDrawingNo, source.FrameKind, source.Quantity, source.BasicSize, source.CutSize,
                source.PartCode);

            clone.VerifyStatus = source.VerifyStatus;
            clone.MemberName = memberName ?? string.Empty;
            clone.MemberNameAiSuggestion = source.MemberNameAiSuggestion;
            clone.HeightMin = source.HeightMin;
            clone.HeightMax = source.HeightMax;
            clone.WidthMin = source.WidthMin;
            clone.WidthMax = source.WidthMax;
            clone.Mitokomi = source.Mitokomi;
            clone.CutFormula = source.CutFormula;
            clone.UsageKind = source.UsageKind;
            clone.SpecialNote = source.SpecialNote;
            clone.Remark = BuildPositionRemark(source.Remark, position);
            // 原始備考清空：备注里已经有「位置：」标记，后续参照先拆条不会再拆一次
            clone.RawRemark = string.Empty;
            clone.SourceKind = source.SourceKind;
            clone.SourceTag = source.SourceTag;
            clone.SourceFile = source.SourceFile;
            clone.PdfFile = source.PdfFile;
            clone.LoginTime = source.LoginTime;

            return clone;
        }

        /// <summary>备注追加位置说明：<c>位置：右</c>（原备注非空时用 <c>；</c> 接在后面）。</summary>
        private static string BuildPositionRemark(string remark, string position)
        {
            string marker = CmdCalloutPartSplitter.RemarkPositionPrefix + (position ?? string.Empty);

            return string.IsNullOrEmpty(remark) ? marker : remark + "；" + marker;
        }

        /// <summary>
        /// 取拆条时要解析的「備考」：优先 <see cref="PartBasicInfo.RawRemark"/>（原始值），
        /// 从数据库读出的行没有原始值时才退回 <see cref="PartBasicInfo.Remark"/>。
        /// <para>
        /// 已经拆过的行（备注里带 <see cref="RemarkReferenceSplitPrefix"/>）直接返回备注本身，
        /// 不再看原始值 —— 否则同一行会被重复拆条。
        /// </para>
        /// </summary>
        /// <param name="part">要拆条的部品行。</param>
        private static string ResolveReferenceRemark(PartBasicInfo part)
        {
            if (part == null)
            {
                return string.Empty;
            }

            string remark = part.Remark ?? string.Empty;

            if (remark.IndexOf(RemarkReferenceSplitPrefix, StringComparison.Ordinal) >= 0)
            {
                return remark;
            }

            return string.IsNullOrWhiteSpace(part.RawRemark) ? remark : part.RawRemark;
        }

        /// <summary>
        /// 把「備考」里的参照先拆成列表，并把<b>省略的前缀</b>补回来：
        /// <c>H310C10004/C10011/C10018</c> → <c>H310C10004</c> / <c>H310C10011</c> / <c>H310C10018</c>。
        /// <para>
        /// <b>什么时候算参照先</b>：備考 用斜线（半角 <c>/</c> / 全角 <c>／</c>）分隔成 1 段以上，
        /// 且每段都像図番（字母 + 数字、长度 6～<see cref="PartBasicInfoRepository.ReferenceTagLength"/> 位、
        /// 见 <see cref="LooksLikeDrawingNo"/>）。含「取説」之类非図番文字的備考<b>不算</b>参照先。
        /// <b>只有 1 段也返回 true</b>（列表 1 个）：调用方不拆条，但要把这个值写进「参照元」。
        /// </para>
        /// <para>
        /// <b>前缀补全</b>：以第 1 个<b>完整位数</b>（<see cref="PartBasicInfoRepository.ReferenceTagLength"/> 位）
        /// 的分段为基准，不足位数的分段补上它的前 <c>10 - 分段长度</c> 位
        /// （<c>C10011</c> 6 位 → 补 <c>H310</c> → <c>H310C10011</c>）。
        /// 一个完整図番都没有时原样返回（不猜前缀）。
        /// </para>
        /// <para>
        /// 已经拆过的行（备注含 <see cref="RemarkReferenceSplitPrefix"/>）不再解析。
        /// </para>
        /// </summary>
        /// <param name="remark">原始「備考」列的原文（通常 = 行的 <see cref="PartBasicInfo.RawRemark"/>；
        /// 从数据库读出的行没有原始值时 = 行的「备注」）。</param>
        /// <param name="referenceTags">解析出来的参照先（补全前缀后）；不是参照先时为空列表。</param>
        /// <returns>true = 備考 是参照先（1 段以上）；false = 不是参照先 / 已经拆过。</returns>
        public static bool TryResolveReferenceTags(string remark, out List<string> referenceTags)
        {
            referenceTags = new List<string>();

            if (string.IsNullOrWhiteSpace(remark) ||
                remark.IndexOf(RemarkReferenceSplitPrefix, StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            string[] segments = remark.Split(ReferenceTagSeparators);
            List<string> values = new List<string>();

            foreach (string segment in segments)
            {
                string value = Normalize(segment);

                if (value.Length == 0)
                {
                    continue;
                }

                if (!LooksLikeDrawingNo(value))
                {
                    // 有一段不像図番（如「取説」「下表参照」）→ 整条備考 不当作参照先
                    return false;
                }

                values.Add(value);
            }

            if (values.Count == 0)
            {
                return false;
            }

            // 前缀的基准 = 第 1 个完整位数（10 位）的分段
            string prefixSource = null;

            foreach (string value in values)
            {
                if (value.Length == PartBasicInfoRepository.ReferenceTagLength)
                {
                    prefixSource = value;
                    break;
                }
            }

            if (prefixSource != null)
            {
                for (int index = 0; index < values.Count; index++)
                {
                    string value = values[index];

                    if (value.Length >= PartBasicInfoRepository.ReferenceTagLength)
                    {
                        continue;
                    }

                    string prefix = prefixSource.Substring(0,
                        PartBasicInfoRepository.ReferenceTagLength - value.Length);

                    if (prefix.Length > 0 &&
                        !value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        // H310C10004 的 C10011 → H310C10011（省略的 H310 加回来）
                        values[index] = prefix + value;
                    }
                }
            }

            referenceTags = values;

            return true;
        }

        /// <summary>
        /// 把「備考」拆成参照先（図番）列表：<b>2 段以上</b>时返回 true（= 需要拆条），
        /// 1 段 / 不是参照先 / 已经拆过时返回 false（<paramref name="referenceTags"/> 为空列表）。
        /// 具体解析规则见 <see cref="TryResolveReferenceTags"/>。
        /// </summary>
        /// <param name="remark">原始「備考」的原文（通常 = 行的 <see cref="PartBasicInfo.RawRemark"/>；
        /// 从数据库读出的行没有原始值时 = 行的「备注」）。</param>
        /// <param name="referenceTags">拆出来的参照先（补全前缀后）；不拆时为空列表。</param>
        /// <returns>true = 需要拆条（2 段以上参照先）；false = 不拆。</returns>
        public static bool TrySplitReferenceTags(string remark, out List<string> referenceTags)
        {
            if (!TryResolveReferenceTags(remark, out referenceTags))
            {
                return false;
            }

            if (referenceTags.Count >= 2)
            {
                return true;
            }

            referenceTags = new List<string>();

            return false;
        }

        /// <summary>
        /// 这一段像不像図番：只含字母 / 数字 / 连字符，字母与数字都有，
        /// 长度 6～<see cref="PartBasicInfoRepository.ReferenceTagLength"/> 位
        /// （<c>H310C10004</c> / <c>C10011</c> 算；<c>取説</c> / <c>下表参照</c> 不算）。
        /// </summary>
        private static bool LooksLikeDrawingNo(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length < 6 ||
                value.Length > PartBasicInfoRepository.ReferenceTagLength)
            {
                return false;
            }

            bool hasLetter = false;
            bool hasDigit = false;

            foreach (char c in value)
            {
                if (char.IsLetter(c))
                {
                    hasLetter = true;
                }
                else if (char.IsDigit(c))
                {
                    hasDigit = true;
                }
                else if (c != '-')
                {
                    return false;
                }
            }

            return hasLetter && hasDigit;
        }

        /// <summary>
        /// 把 <paramref name="folder"/> 下的部品機能情報 CSV 加入清单（存在才加）。
        /// 先找 <paramref name="fileName"/>，没有时再找 <paramref name="fallbackFileName"/>
        /// （基本図：<c>01_基本図_部品機能情報.csv</c> → 退回 <c>01_アッセンブリ図_部品機能情報.csv</c>；
        /// アッセンブリ図：<c>01_アッセンブリ図_部品機能情報.csv</c> → 旧名 <c>LT_STEP1.csv</c>）。
        /// </summary>
        private static void AddSource(List<CmdPartSource> sources, string folder, int page,
            string fileName, string fallbackFileName)
        {
            if (!Directory.Exists(folder))
            {
                return;
            }

            string csvPath = Path.Combine(folder, fileName);

            if (!File.Exists(csvPath) && !string.IsNullOrWhiteSpace(fallbackFileName))
            {
                // 兼容别的文件名（基本図 没有 01_基本図_… 时用 01_アッセンブリ図_…；
                // アッセンブリ図 的旧分解结果里可能还留着 LT_STEP1.csv）
                csvPath = Path.Combine(folder, fallbackFileName);
            }

            if (File.Exists(csvPath))
            {
                sources.Add(new CmdPartSource(csvPath, page));
            }
        }

        // ── 列名映射 ─────────────────────────────────────────────────────────

        /// <summary>
        /// 按列名把表头解析成「字段 → 列号」：先完全一致匹配，再退到「包含」匹配；
        /// 已被占用的列不会再分配给别的字段。
        /// <para>
        /// <b>「切断寸法」排在「基本寸法」前面</b>：基本寸法的候选名里有兜底的「寸法」（包含匹配），
        /// 先分配的话会把只有「切断寸法」列的表头抢走（结果切断寸法 一列都读不到）。
        /// 先分配切断寸法 后，剩下的「寸法」列才归基本寸法。
        /// </para>
        /// </summary>
        private static Dictionary<string, int> ResolveColumns(string[] header)
        {
            Dictionary<string, int> columns = new Dictionary<string, int>(StringComparer.Ordinal);
            HashSet<int> used = new HashSet<int>();

            columns["番号"] = ResolveColumn(header, used, NumberHeaders);
            columns["部品コード"] = ResolveColumn(header, used, PartCodeHeaders);
            columns["部品名"] = ResolveColumn(header, used, PartNameHeaders);
            columns["部品図番"] = ResolveColumn(header, used, PartDrawingNoHeaders);
            columns["枠区分"] = ResolveColumn(header, used, FrameKindHeaders);
            columns["員数"] = ResolveColumn(header, used, QuantityHeaders);
            columns["切断寸法"] = ResolveColumn(header, used, CutSizeHeaders);
            columns["基本寸法"] = ResolveColumn(header, used, BasicSizeHeaders);
            // 「備考」放在最后分配：它的候选名（備考 / 備考欄 / 备注）不会和其它列抢
            columns["備考"] = ResolveColumn(header, used, RemarkHeaders);

            return columns;
        }

        /// <summary>取某个字段的列号（没有该列时返回 -1）。</summary>
        private static int Column(Dictionary<string, int> columns, string key)
        {
            int index;

            return columns.TryGetValue(key, out index) ? index : -1;
        }

        /// <summary>在表头里找列号：先完全一致，再「包含」；找不到返回 -1。</summary>
        private static int ResolveColumn(string[] header, HashSet<int> used, string[] candidates)
        {
            if (header == null || candidates == null)
            {
                return -1;
            }

            foreach (string candidate in candidates)
            {
                string key = Normalize(candidate);

                if (key.Length == 0)
                {
                    continue;
                }

                for (int c = 0; c < header.Length; c++)
                {
                    if (used.Contains(c))
                    {
                        continue;
                    }

                    if (string.Equals(Normalize(header[c]), key, StringComparison.Ordinal))
                    {
                        used.Add(c);

                        return c;
                    }
                }
            }

            foreach (string candidate in candidates)
            {
                string key = Normalize(candidate);

                if (key.Length == 0)
                {
                    continue;
                }

                for (int c = 0; c < header.Length; c++)
                {
                    if (used.Contains(c))
                    {
                        continue;
                    }

                    if (Normalize(header[c]).IndexOf(key, StringComparison.Ordinal) >= 0)
                    {
                        used.Add(c);

                        return c;
                    }
                }
            }

            return -1;
        }

        // ── CSV 读取（RFC 4180，与 CadPartSplitter 的 CsvFile 一致） ─────────

        /// <summary>
        /// 读取 CSV：逗号分隔、双引号包裹的字段内可含逗号 / 换行、内部引号用两个引号转义；
        /// BOM 由 <see cref="File.ReadAllText(string, Encoding)"/> 自动丢弃。
        /// <para>internal：<see cref="CmdMachiningPartAnalyzer"/>（加工図 的見込み表 / 部品表）也用它读
        /// <c>tables\table_NN.csv</c>，解析规则与アッセンブリ図 / 基本図 完全一致。</para>
        /// </summary>
        internal static List<string[]> ReadCsv(string path)
        {
            List<string[]> rows = new List<string[]>();
            string text = File.ReadAllText(path, Encoding.UTF8);

            if (text.Length == 0)
            {
                return rows;
            }

            List<string> row = new List<string>();
            StringBuilder field = new StringBuilder();
            bool inQuotes = false;
            int i = 0;

            while (i < text.Length)
            {
                char ch = text[i];

                if (inQuotes)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"')
                        {
                            field.Append('"');
                            i += 2;

                            continue;
                        }

                        inQuotes = false;
                        i++;

                        continue;
                    }

                    field.Append(ch);
                    i++;

                    continue;
                }

                switch (ch)
                {
                    case '"':
                        inQuotes = true;
                        i++;
                        break;

                    case ',':
                        row.Add(field.ToString());
                        field.Length = 0;
                        i++;
                        break;

                    case '\r':
                        i++;
                        break;

                    case '\n':
                        row.Add(field.ToString());
                        field.Length = 0;
                        rows.Add(row.ToArray());
                        row.Clear();
                        i++;
                        break;

                    default:
                        field.Append(ch);
                        i++;
                        break;
                }
            }

            if (field.Length > 0 || row.Count > 0)
            {
                row.Add(field.ToString());
                rows.Add(row.ToArray());
            }

            return rows;
        }

        // ── 小工具 ───────────────────────────────────────────────────────────

        /// <summary>取指定列的文本（列号为 -1 或越界时返回空字符串）。</summary>
        internal static string Cell(string[] row, int column)
        {
            if (row == null || column < 0 || column >= row.Length)
            {
                return string.Empty;
            }

            return (row[column] ?? string.Empty).Trim();
        }

        /// <summary>切断寸法 没值时图纸表格里用的占位符（半角 / 全角横线、长音符）。</summary>
        private static readonly char[] CutSizePlaceholderChars =
            { '-', '－', '‐', '−', '―', '—', '–', 'ｰ', 'ー' };

        /// <summary>
        /// 「切断寸法」的值：<b>整格都是占位符</b>（<c>-</c> / <c>－</c> …）时按「没有值」返回空字符串，
        /// 其余（<c>900</c> / <c>900×450</c> / <c>900-2</c> …）原样返回。
        /// 图纸表格里没有切断寸法 的行写的是「-」，原样入库会让部品基本情報一覧 每行都显示「-」，
        /// 所以这里统一转成空。
        /// </summary>
        private static string NormalizeCutSize(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            string text = value.Trim();

            foreach (char c in text)
            {
                if (!char.IsWhiteSpace(c) && Array.IndexOf(CutSizePlaceholderChars, c) < 0)
                {
                    return text;
                }
            }

            return string.Empty;
        }

        /// <summary>归一化：去掉半角 / 全角空格与换行（PDF 表头常被拆成两行）。</summary>
        internal static string Normalize(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value.Replace(" ", string.Empty)
                        .Replace("\u3000", string.Empty)
                        .Replace("\r", string.Empty)
                        .Replace("\n", string.Empty)
                        .Trim();
        }

        /// <summary>整行都是空白（尾部空行、合并单元格造成的空行）。</summary>
        internal static bool IsEmptyRow(string[] row)
        {
            if (row == null)
            {
                return true;
            }

            foreach (string cell in row)
            {
                if (Normalize(cell).Length > 0)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>解析「番号」：支持「1」「1.」「001」「 2 」，失败返回 false。</summary>
        private static bool TryParseNumber(string value, out int number)
        {
            number = 0;

            string text = Normalize(value).Trim('.', ')', '）', '-', '－');

            if (text.Length == 0)
            {
                return false;
            }

            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number);
        }

        /// <summary>把表头拼成一行，便于在日志里看清「为什么没匹配上」。</summary>
        private static string JoinHeader(string[] header)
        {
            if (header == null || header.Length == 0)
            {
                return "（空）";
            }

            List<string> cells = new List<string>();

            foreach (string cell in header)
            {
                string text = Normalize(cell);
                cells.Add(text.Length == 0 ? "''" : text);
            }

            return string.Join(" | ", cells.ToArray());
        }

        /// <summary>从「&lt;図番&gt;_P3」这类文件夹名取出页码；不匹配返回 0。</summary>
        private static int ParsePageSuffix(string folderName, string drawingNo)
        {
            if (string.IsNullOrEmpty(folderName) || string.IsNullOrEmpty(drawingNo))
            {
                return 0;
            }

            string prefix = drawingNo + "_P";

            if (!folderName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            string digits = folderName.Substring(prefix.Length);
            int page;

            if (int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out page) && page > 0)
            {
                return page;
            }

            return 0;
        }
    }
}
