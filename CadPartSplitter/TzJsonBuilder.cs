using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using ExcelDataReader;

namespace CadPartSplitter
{
    /// <summary>
    /// 特注品.json 里的一条明细 = Excel 部品表（「カメラ」sheet）的一行：
    /// 品種 / 部品名 / 枠区分 / 部品コード / 追加対応特注寸法，
    /// 外加来源信息（文件名 / 図番号 / 表名 / 行号），方便下游回溯到是哪个 Excel 的哪一行。
    /// </summary>
    public sealed class TzEntry
    {
        /// <summary>来源 Excel 的文件名（带扩展名，例如 <c>H310Z10004.XLS</c>）。</summary>
        public string File { get; set; }

        /// <summary>図番号：Excel 文件名去扩展名（例如 <c>H310Z10004</c>）。</summary>
        public string DrawingNumber { get; set; }

        /// <summary>这条明细所在的表名（正常就是 <c>カメラ</c>）。</summary>
        public string Sheet { get; set; }

        /// <summary>这条明细在 Excel 里的行号（1 起，指整张表的行序，不是明细序号）。</summary>
        public int Row { get; set; }

        /// <summary>品種。</summary>
        public string Variety { get; set; }

        /// <summary>部品名。</summary>
        public string PartName { get; set; }

        /// <summary>枠区分。</summary>
        public string FrameKind { get; set; }

        /// <summary>部品コード。</summary>
        public string PartCode { get; set; }

        /// <summary>員数（数量）。原表没有这一列时为空串。</summary>
        public string Quantity { get; set; }

        /// <summary>追加対応特注寸法。</summary>
        public string SpecialSize { get; set; }

        /// <summary>
        /// 開発番号（任意列）。部品表に「開発番号」列があるときだけ取る（例：<c>I400/I402</c> / <c>H310</c>）。
        /// 1 格に複数書かれているとき（<c>I400/I402</c> = 2 つの開発番号）は原文のまま入れる
        /// （分割は使う側で行う）。取れなかったときは空文字。
        /// <para>
        /// 開発番号はアッセンブリ図 PDF 名の先頭と一致する（<c>I400</c> → <c>I400U10004…pdf</c>）ので、
        /// 下流（MSIFAITOOLS 第 4 步「特注品.json 部品追加」）はこの値で PDF を突き合わせる。
        /// </para>
        /// </summary>
        public string DevelopmentNumber { get; set; }

        /// <summary>
        /// 这条明细是谁判出来的：<c>rule</c> = <c>TzJsonBuilder</c> 的规则（5 列标题 / 分块版式）、
        /// <c>adaptive</c> = 自适应版式（表头是同义列名时按「列角色」认）、
        /// <c>ai</c> = AI 判定补足（见 <see cref="TzAiExtractor"/>）。
        /// 下游只按那些字段取数，不认识这个字段也没有影响。
        /// </summary>
        public string Source { get; set; }
    }

    /// <summary>
    /// Excel 部品表 → <c>classify\特注品.json</c>：流水线的第一步
    /// （开始分解时先生成，早于分割、<c>tables\*.csv</c> 与 <c>01_…</c> / <c>02_…</c> 两张成品清单）。
    ///
    /// 做两件事：
    /// <list type="number">
    ///   <item>扫「图纸文件夹」里的所有 Excel（<c>.xls</c> / <c>.xlsx</c> / <c>.xlsm</c>，
    ///         <c>~$</c> 临时文件与 <c>AiAppData</c> 里的产物跳过）；</item>
    ///   <item>每个工作簿读「カメラ」sheet 的部品表，取出这五列
    ///         <c>品種 / 部品名 / 枠区分 / 部品コード / 追加対応特注寸法</c>；
    ///         原表另有 <c>員数 / 数量 / 入数 / 個数</c> 列时一并取 <c>員数</c>（没有就留空），
    ///         表头有 <c>開発番号</c> 列时一并取 <c>開発番号</c>（没有就留空；
    ///         <c>I400/I402</c> のように 1 格に 2 つ書かれていることがあり、そのまま原文で入れる），
    ///         汇总成一份 <c>&lt;输出根目录&gt;\classify\特注品.json</c>
    ///         （与 <c>PdfInfoList.txt</c> 同目录，整批共用一份）。</item>
    /// </list>
    ///
    /// 表头认法（与 <see cref="LtStep2Builder"/> 一样按「列名」认，不按列号）：
    ///   · 往下逐行扫（不设深度上限，表头上方的表题 / 変更履歴 / 図面情報都能跳过），
    ///     同一行（或相邻 2~3 行拼起来，表头被拆行时常见）里凑齐这 5 个列名才算找到表头；
    ///   · 先按「整格等于列名」找，找不齐再按「以列名开头」找（表头写成「部品名 ： 縦枠上部スペーサー」那种）；
    ///   · 列名被拆在**同一列的上下两行**时（上面「追加対応」、下面「特注寸法」），
    ///     按「同列上下拼接」再认一遍 —— 一格一格认的做法在这种版式上永远凑不齐 5 个列名；
    ///   · 表头下面一条明细占一行；遇到空行、表头又出现一次（新的一块表）、
    ///     或整行既没有部品名也没有部品コード（合计行 / 备注行）就收这一块；
    ///   · 一份工作簿里有多块这样的表也照样收；
    ///   · 品種 空着（合并单元格的续行）时沿用上一行的值 —— 与 <c>02_要領図_部品機能情報.csv</c> 的摊平一致。
    ///
    /// 合并单元格：Excel 的合并格只有左上角那格有值，其余格读出来是空。<c>ReadSheet</c> 读完按
    /// <c>reader.MergeCells</c> 把**单列纵向**的合并摊平（<see cref="ExpandMergedCells"/>：
    /// 部品コード / 品種 一格盖多行 → 那几行就是同一个值；横向合并不摊平，免得把部品名复制进别的列）。
    ///
    /// 选表规则：工作簿里有名为「カメラ」的表就**只读这一张**（其余表是 <c>_表題入力</c> /
    /// <c>変更履歴</c> 这类输入表，混进来只会把「図番欄 / 承認者名欄」当成部品明细）；名字里带
    /// 「カメラ」的（「カメラ表」之类）也算；都没有时才退回「每张表都按上面那套 5 列标题找一遍」。
    /// 「カメラ」表里一条明细都没收到时**不再退到其它表** —— 只记日志，版式问题看诊断导出。
    ///
    /// 认不出 5 列标题时的兜底，按顺序一层层往下试（前一层收到明细就不再往下）：
    ///   · 「分块版式」（<c>H310Z10004.XLS</c> 的「カメラ」表）：块见出し当 枠区分 +
    ///     <c>追加部品セット ： …（ MZA674 ）</c> 给 部品名 / 部品コード + 每组 品種 × 追加対応特注寸法；
    ///   · 「自适应版式」（<see cref="CollectAdaptiveEntries"/>）：表头写的是**同义列名**
    ///     （<c>品名 / 品番 / 型式 / 特注内容 …</c>）时按「列角色」认列 ——
    ///     <c>I400Z10006.xls</c> 的「カメラ」表（<c>開発番号 / 品種 / 追加する部品セットの部品番号</c>
    ///     3 列）靠这一层收出 15 条：<c>MZC337</c> 一格盖 R3~R15 的 13 行、<c>MZC□338</c> 一格盖
    ///     R16~R17 的 2 行，续行沿用上一行的 部品コード（合并单元格的语义）；
    ///   · 「AI 判定与补足」（<c>--tz-ai</c>，默认关闭，见 <see cref="TzAiExtractor"/>）。
    ///
    /// 读取用 ExcelDataReader（只读，不依赖机器上装没装 Excel）：
    /// <c>.xls</c> 是老 BIFF 格式，文字按文件里的代码页解，兜底代码页用 932（日文 Shift-JIS）。
    ///
    /// 输出：UTF-8 不带 BOM 的 JSON（与 <c>parts_info.json</c> 同一约定），
    /// 字段内的换行按项目统一规则压成 <c>~</c>（同 <see cref="CsvFile.SingleLine"/>）。
    /// 扫不到 Excel、或一张表都没凑齐那 5 列时不写文件，也不删旧文件 ——
    /// 它是整批共用的一份，单张重跑不该把它清掉，只记日志。
    /// 一个工作簿一条明细都没收到时，把读到的工作表原样导成 CSV 放到
    /// <c>&lt;classify&gt;\tz_debug\</c>（<c>文件名__表名.csv</c>）：表头到底写在第几行、
    /// 五个列名到底怎么写，打开这份 CSV 一眼就能对上版式，不用专门去开 Excel。
    /// </summary>
    public static class TzJsonBuilder
    {
        /// <summary>
        /// 输出文件名（放在 <c>classify</c> 目录下，与 <c>PdfInfoList.txt</c> 同级）。
        /// 旧名是 <c>tz.json</c>（升级前生成的旧文件不再读取，重跑一次分解即可）。
        /// </summary>
        public const string OutputFileName = "特注品.json";

        /// <summary>
        /// 优先读的表名：<c>H310Z10004.XLS</c> 那种部品表放在「カメラ」表里，
        /// 工作簿有这张表就只读它。表名比较前经 <see cref="CsvFile.Normalize"/>（去空格 / 换行）。
        /// </summary>
        public const string PreferredSheetName = "カメラ";

        /// <summary>品種列（以下五个列名即要抽出来的五列）。</summary>
        public const string VarietyKeyword = "品種";

        /// <summary>部品名列。</summary>
        public const string PartNameKeyword = "部品名";

        /// <summary>枠区分列。</summary>
        public const string FrameKeyword = "枠区分";

        /// <summary>部品コード列。</summary>
        public const string PartCodeKeyword = "部品コード";

        /// <summary>追加対応特注寸法列。</summary>
        public const string SpecialSizeKeyword = "追加対応特注寸法";

        /// <summary>
        /// 員数（数量）列。原表有这一列就一并取出来，没有也不影响那五列；
        /// 与 <c>MSIFAITOOLS</c> 的特注品 CSV 用同一个字段名（下游按「員数」取数）。
        /// </summary>
        public const string QuantityKeyword = "員数";

        /// <summary>
        /// 開発番号列（任意列）。部品表にこの列があるときだけ取る
        /// （<c>I400Z10006.xls</c> の「カメラ」表：<c>I400/I402</c> / <c>I401</c> …）。
        /// 1 格に <c>I400/I402</c> のように 2 つ書かれていることがある（= 2 つの開発番号）。
        /// </summary>
        public const string DevelopmentNumberKeyword = "開発番号";

        /// <summary>
        /// 表头里认哪些写法算「開発番号」列（表記ゆれ吸収用）。
        /// </summary>
        private static readonly string[] DevelopmentNumberAliases =
        {
            DevelopmentNumberKeyword, "開発No", "開発NO", "開発番号欄", "開発コード"
        };

        /// <summary>
        /// 表头里认哪些写法算「員数」列（与 <c>CmdSpecialProductCsvExporter</c> 的
        /// <c>QuantityHeaders</c> 同一套，另加 個数）。
        /// </summary>
        private static readonly string[] QuantityAliases =
        {
            QuantityKeyword, "员数", "数量", "入数", "個数"
        };

        /// <summary>要抽出来的五列，顺序即表头认列的匹配顺序。</summary>
        private static readonly string[] ColumnNames =
        {
            VarietyKeyword, PartNameKeyword, FrameKeyword, PartCodeKeyword, SpecialSizeKeyword
        };

        /// <summary>
        /// 写进 <c>特注品.json</c> 的 <c>columns</c> 与每条明细的字段顺序：
        /// 五列 + 可选的 <c>員数</c> + 可选的 <c>開発番号</c>（与 MSIFAITOOLS 的特注品 CSV 列序一致）。
        /// </summary>
        private static readonly string[] OutputColumnNames =
        {
            VarietyKeyword, PartNameKeyword, FrameKeyword, PartCodeKeyword, QuantityKeyword, SpecialSizeKeyword,
            DevelopmentNumberKeyword
        };

        /// <summary>特注品.json 里 <c>source</c> 字段：规则（5 列标题 / 分块版式）判出来的明细。</summary>
        public const string SourceRule = "rule";

        /// <summary>
        /// <c>source</c> 字段的另一个值：靠「自适应版式」收出来的明细
        /// （表头写的是同义列名、版式既不是 5 列也不是分块版式，见 <see cref="CollectAdaptiveEntries"/>）。
        /// 下游只按那五个字段取数，认不认识这个值都没有影响。
        /// </summary>
        public const string SourceAdaptive = "adaptive";

        /// <summary>
        /// 表头最多拆成几行来拼（图纸导出的 Excel 常把表头压在 2 行里，
        /// 也有把「追加対応」/「特注寸法」上下两行写在**同一列**里的）。
        /// </summary>
        private const int MaxHeaderRows = 3;

        /// <summary>
        /// 「分块版式」的关键字：行里任何一格含这个字样，就是
        /// 「追加部品セット ： 片引戸用部品セット（ MZA674 ）」那种行 —— 部品名与部品コード 都在这行里。
        /// </summary>
        private const string PartSetKeyword = "追加部品セット";

        /// <summary>分块版式里当「块标题（枠区分）」认的最大字数；超出的当注記行，不当标题。</summary>
        private const int BlockTitleMaxLength = 20;

        /// <summary>
        /// 一条明细都没收到时，把读到的工作表原样导成 CSV 放在 <c>&lt;classify&gt;\tz_debug\</c>，
        /// 用来对照「表头到底写在第几行、五个列名到底怎么写」。
        /// 这里是单个工作表最多导多少行。
        /// </summary>
        private const int DumpMaxRows = 400;

        /// <summary>导出诊断 CSV 时最多写多少列（表很宽时右半边多半是备注，用不着）。</summary>
        private const int DumpMaxColumns = 60;

        /// <summary>一格最多导多少字符（整段说明文截断，诊断只需要看表头怎么写）。</summary>
        private const int DumpMaxCellLength = 200;

        /// <summary>一个工作簿里最多导几张表（表太多时只导前几张，免得刷屏）。</summary>
        private const int DumpMaxSheets = 5;

        /// <summary>诊断 CSV 放在 <c>classify</c> 下的哪个子目录。</summary>
        private const string DumpFolderName = "tz_debug";

        /// <summary>能读的 Excel 扩展名（<c>.xlsb</c> ExcelDataReader 不支持，不列进来）。</summary>
        private static readonly string[] ExcelExtensions = { ".xls", ".xlsx", ".xlsm" };

        /// <summary>老 <c>.xls</c> 没写代码页时的兜底代码页：932 = 日文 Shift-JIS。</summary>
        private const int FallbackCodePage = 932;

        // ── 生成 ──────────────────────────────────────────────────────────────

        /// <summary>
        /// 扫 <paramref name="excelFolder"/> 下的 Excel 部品表，汇总写出
        /// <c>&lt;classifyDirectory&gt;\特注品.json</c>。
        /// </summary>
        /// <param name="excelFolder">要扫的文件夹（图纸所在文件夹）。不存在时什么都不做。</param>
        /// <param name="classifyDirectory"><c>classify</c> 目录（特注品.json 写在这里）；留空时跳过。</param>
        /// <param name="recursive">是否连子文件夹一起扫（与批量模式的 <c>--recursive</c> 保持一致）。</param>
        /// <param name="opts">参数 / 日志（可为 null）。</param>
        /// <returns>写出的 特注品.json 全路径；未生成时返回 null。</returns>
        public static string Build(string excelFolder, string classifyDirectory, bool recursive, DetectorOptions opts)
        {
            DetectorOptions o = opts ?? new DetectorOptions();

            if (!o.BuildTzJson)
            {
                o.Log("[INFO] 特注品.json（Excel 部品表）已关闭（BuildTzJson = false）。");
                return null;
            }

            if (string.IsNullOrWhiteSpace(excelFolder) || !Directory.Exists(excelFolder))
            {
                o.Log("[INFO] 特注品.json：扫描文件夹不存在（" + (excelFolder ?? "空") + "），跳过。");
                return null;
            }

            if (string.IsNullOrWhiteSpace(classifyDirectory))
            {
                o.Log("[INFO] 特注品.json：分类目录为空，跳过。");
                return null;
            }

            List<string> files = FindExcelFiles(excelFolder, recursive);

            if (files.Count == 0)
            {
                o.Log("[INFO] 特注品.json：文件夹里没有 Excel（.xls / .xlsx / .xlsm），不生成 "
                      + OutputFileName + "（旧文件保持不动）。");
                return null;
            }

            o.Log("[INFO] 特注品.json：扫到 " + files.Count + " 个 Excel（" + Path.GetFullPath(excelFolder)
                  + (recursive ? "，含子文件夹" : "，仅当前文件夹") + "），读 "
                  + string.Join(" / ", ColumnNames) + " 五列（有員数 / 数量列时一并取）。");

            // AI 判定与补足（默认关闭，--tz-ai 打开）：
            // 没配密钥 / 接口不可用只记日志、不打断 特注品.json —— AI 是补足，不是前置条件。
            TzAiExtractor ai = null;

            if (o.TzAiMode != TzAiMode.Off)
            {
                try
                {
                    ai = TzAiExtractor.Create(o);

                    o.Log("[INFO] 特注品.json：AI 判定已启用（"
                          + (ai.Mode == TzAiMode.Always ? "每张表复核补齐" : "规则一条都没收到时兜底")
                          + "，模型 " + ai.Options.Model + "，配置来源 " + ai.Options.ConfigurationSource + "）。");
                }
                catch (Exception ex)
                {
                    o.Log("[WARN] 特注品.json：AI 判定已跳过（" + ex.Message + "）。");
                }
            }

            var aiStats = new TzAiStats();

            var items = new List<TzEntry>();
            int usedFiles = 0;

            // 一条明细都没收到时，把读到的工作表原样导到这里：表头到底写在哪儿、五个列名怎么写，
            // 看导出的 CSV 一眼就知道（不用装读取器、也不用开 Excel）。
            string dumpDirectory = Path.Combine(classifyDirectory, DumpFolderName);

            foreach (string file in files)
            {
                List<TzEntry> rows;

                try
                {
                    rows = ReadWorkbook(file, o, dumpDirectory, ai, aiStats);
                }
                catch (Exception ex)
                {
                    // 外部文件不可控（损坏 / 加了打开密码 / 被别的进程独占）：跳过这一个文件，
                    // 不打断整批（与批量处理「单张失败不影响后面的图纸」同一策略）。
                    o.Log("[WARN] 特注品.json：读不动 " + Path.GetFileName(file)
                          + "（" + ex.GetType().Name + "：" + ex.Message + "），跳过这个文件。");
                    continue;
                }

                if (rows.Count == 0)
                {
                    o.Log("[INFO] 特注品.json：" + Path.GetFileName(file) + " 里既没找到同时含 "
                          + string.Join(" / ", ColumnNames) + " 的表头，也不是「追加部品セット + 品種」那种分块版式，跳过"
                          + "（该表的原样导出见 " + dumpDirectory + " 里的 CSV）。");
                    continue;
                }

                usedFiles++;
                items.AddRange(rows);

                o.Log("[INFO] 特注品.json：" + Path.GetFileName(file) + " → " + rows.Count + " 条明细。");
            }

            if (aiStats.CallCount > 0)
            {
                o.Log("[INFO] 特注品.json：AI 判定调用 " + aiStats.CallCount + " 次：返回 "
                      + aiStats.ParsedItemCount + " 条，回原表核对通过 " + aiStats.AcceptedItemCount
                      + " 条，丢弃 " + aiStats.RejectedItemCount + " 条（另有 " + aiStats.RejectedValueCount
                      + " 个字段在原表里找不到，已丢掉）"
                      + (aiStats.AiTextValueCount > 0
                          ? "；" + aiStats.AiTextValueCount + " 个字段取自长格子里的那一段"
                          : string.Empty)
                      + "。");
            }

            foreach (string note in aiStats.Notes)
            {
                o.Log("[INFO] 特注品.json：AI：" + note);
            }

            if (items.Count == 0)
            {
                // 一条明细都没收到：不写空的 特注品.json（整批共用一份，写成空的会把上一次的成果清掉）
                o.Log("[INFO] 特注品.json：" + files.Count + " 个 Excel 既没凑齐 "
                      + string.Join(" / ", ColumnNames) + " 五列、也没有分块版式，不写 " + OutputFileName
                      + "（旧文件保持不动）；表头实际怎么写见 " + dumpDirectory
                      + " 里导出的 CSV（没有导出说明那张表是空的）。");
                return null;
            }

            string path;

            try
            {
                Directory.CreateDirectory(classifyDirectory);
                path = Path.Combine(classifyDirectory, OutputFileName);
                WriteJson(path, excelFolder, files.Count, items);
            }
            catch (IOException ex)
            {
                o.Log("[WARN] 特注品.json：写文件失败（" + ex.GetType().Name + "：" + ex.Message + "）。");
                return null;
            }
            catch (UnauthorizedAccessException ex)
            {
                o.Log("[WARN] 特注品.json：无权限写 " + classifyDirectory + "（" + ex.GetType().Name + "）。");
                return null;
            }

            o.Log("[INFO] 特注品.json：" + files.Count + " 个 Excel（有表头的 " + usedFiles + " 个）→ 共 "
                  + items.Count + " 条明细，已保存：" + path);

            return path;
        }

        // ── 枚举 Excel ────────────────────────────────────────────────────────

        /// <summary>
        /// 列出文件夹下的 Excel（默认仅当前层，<paramref name="recursive"/> = true 时含子文件夹），
        /// 按完整路径排序（日志与结果可复现）。
        ///
        /// 跳过两类文件：
        ///   · Excel 打开文件时留下的 <c>~$xxx.xls</c> 临时文件（内容不是工作簿）；
        ///   · 输出目录 <c>AiAppData</c> 里的东西（那是本工具的产物，不是图纸）。
        /// 目录不存在或无权访问时返回空列表，不抛异常。
        /// </summary>
        public static List<string> FindExcelFiles(string directory, bool recursive)
        {
            var files = new List<string>();

            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                return files;

            string[] all;

            try
            {
                all = Directory.GetFiles(
                    directory,
                    "*",
                    recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
            }
            catch (UnauthorizedAccessException)
            {
                return files;
            }
            catch (DirectoryNotFoundException)
            {
                return files;
            }

            foreach (string file in all)
            {
                // 不用 "*.xls" 通配：Windows 上它按 8.3 短名规则还会带出别的文件，
                // 这里逐个比较扩展名（不分大小写）
                string ext = Path.GetExtension(file);
                bool match = false;

                for (int i = 0; i < ExcelExtensions.Length; i++)
                {
                    if (string.Equals(ext, ExcelExtensions[i], StringComparison.OrdinalIgnoreCase))
                    {
                        match = true;
                        break;
                    }
                }

                if (!match)
                    continue;

                if (Path.GetFileName(file).StartsWith("~$", StringComparison.Ordinal))
                    continue;

                if (IsUnderAiAppData(directory, file))
                    continue;

                files.Add(file);
            }

            files.Sort(StringComparer.OrdinalIgnoreCase);
            return files;
        }

        /// <summary>该文件是否落在 <c>&lt;扫描目录&gt;\AiAppData\…</c> 里面（输出目录里的不是图纸）。</summary>
        private static bool IsUnderAiAppData(string root, string file)
        {
            string fullRoot, fullFile;

            try
            {
                fullRoot = Path.GetFullPath(root);
                fullFile = Path.GetFullPath(file);
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (NotSupportedException)
            {
                return false;
            }
            catch (PathTooLongException)
            {
                return false;
            }

            if (fullFile.Length <= fullRoot.Length)
                return false;

            string relative = fullFile.Substring(fullRoot.Length).TrimStart(Path.DirectorySeparatorChar,
                                                                             Path.AltDirectorySeparatorChar);
            string[] parts = relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                                            StringSplitOptions.RemoveEmptyEntries);

            // 任意一层目录名是 AiAppData 就当作产物（含子文件夹扫时的 <子目录>\AiAppData\… 也算）；
            // 最后一段是文件名，不参与比较
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (string.Equals(parts[i], DetectorOptions.AiAppDataFolderName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        // ── 读工作簿 ──────────────────────────────────────────────────────────

        /// <summary>
        /// 读一个工作簿：优先只读「カメラ」表，没有这张表时每张表都按 5 列标题找一遍。
        /// 读不动时把异常抛给调用方（那里按单个文件跳过）。
        /// 一条明细都没收到时，把读到的工作表原样导到 <paramref name="dumpDirectory"/>（诊断用）。
        ///
        /// <para>
        /// <paramref name="ai"/> 非 null 时再做「AI 判定与补足」（<see cref="TzAiMode.Fallback"/> 只在
        /// 规则一条都没收到时调，<see cref="TzAiMode.Always"/> 每张目标表都调），
        /// 统计累加进 <paramref name="aiStats"/>。
        /// </para>
        /// </summary>
        private static List<TzEntry> ReadWorkbook(string path, DetectorOptions o, string dumpDirectory,
            TzAiExtractor ai, TzAiStats aiStats)
        {
            string fileName = Path.GetFileName(path);
            string drawingNumber = Path.GetFileNameWithoutExtension(path);

            // .xls 是老 BIFF：文字代码页读文件头里那个；兜底给 932（日文）——
            // 不给兜底时按 1252 解，日文部品名会变成问号。
            var config = new ExcelReaderConfiguration
            {
                FallbackEncoding = Encoding.GetEncoding(FallbackCodePage),
                LeaveOpen = false
            };

            var sheets = new List<KeyValuePair<string, List<string[]>>>();

            using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (IExcelDataReader reader = ExcelReaderFactory.CreateReader(stream, config))
            {
                int index = 0;

                do
                {
                    index++;
                    string sheetName = GetSheetName(reader, index);
                    List<string[]> grid = ReadSheet(reader);
                    sheets.Add(new KeyValuePair<string, List<string[]>>(sheetName, grid));
                }
                while (reader.NextResult());
            }

            // 先把读到的表名列出来：日志一看就知道工作簿里到底有哪些表、有没有「カメラ」
            if (sheets.Count > 0)
            {
                var sheetNames = new List<string>();

                for (int i = 0; i < sheets.Count && i < 8; i++)
                    sheetNames.Add("「" + sheets[i].Key + "」");

                o.Log("[INFO] 特注品.json：" + fileName + " 共 " + sheets.Count + " 张表："
                      + string.Join(" ", sheetNames.ToArray())
                      + (sheets.Count > sheetNames.Count ? " …" : string.Empty));
            }

            var entries = new List<TzEntry>();
            var targets = new List<KeyValuePair<string, List<string[]>>>();

            // ① 表名正好是「カメラ」→ 只读它（其余表版式不同，混进来只会添噪音）
            foreach (var sheet in sheets)
            {
                if (IsPreferredSheet(sheet.Key, false))
                {
                    targets.Add(sheet);
                    break;      // 「カメラ」只会有一张，命中就不再找
                }
            }

            // ② 表名里带「カメラ」（「カメラ表」「カメラ部品表」之类）→ 也当它是目标表
            if (targets.Count == 0)
            {
                foreach (var sheet in sheets)
                {
                    if (IsPreferredSheet(sheet.Key, true))
                    {
                        targets.Add(sheet);
                        break;
                    }
                }
            }

            // ③ 都没有 → 退回「每张表都按 5 列标题找一遍」
            if (targets.Count == 0)
            {
                targets.AddRange(sheets);

                if (sheets.Count > 0)
                {
                    o.Log("[INFO] 特注品.json：" + fileName + " 里没有名为「" + PreferredSheetName + "」的表，"
                          + "改按 5 列标题在全部 " + sheets.Count + " 张表里找。");
                }
            }
            else
            {
                // 有「カメラ」表：这张工作簿就只读它（其余表是 _表題入力 / 変更履歴 这类输入表）
                o.Log("[INFO] 特注品.json：" + fileName + " 有「" + targets[0].Key + "」表 → 只读这一张"
                      + "（工作簿共 " + sheets.Count + " 张表，其余不读）。");
            }

            foreach (var sheet in targets)
            {
                int before = entries.Count;
                CollectEntries(sheet.Value, fileName, drawingNumber, sheet.Key, entries);

                if (entries.Count > before)
                {
                    o.Log("[INFO] 特注品.json：" + fileName + " 的「" + sheet.Key + "」表 → "
                          + (entries.Count - before) + " 条明细。");
                }
            }

            // 「カメラ」表里一条明细都没收到时**也不退到其它表**：有「カメラ」页就只读这一页。
            // 其余表是 _表題入力 / 変更履歴 这类输入表（I400Z10006.xls 的 _表題入力 里是
            // 「図番欄 / 商品名欄 / 承認者ﾒｰﾙID欄」+ 值），当成部品表读只会把表題信息写进 特注品.json。
            if (entries.Count == 0 && targets.Count > 0 && targets.Count < sheets.Count)
            {
                o.Log("[INFO] 特注品.json：" + fileName + " 的「" + PreferredSheetName + "」表里没认到明细，"
                      + "按设计不再退到其它表（工作簿里有「" + PreferredSheetName + "」页就只读这一页）。");
            }

            // ④ 5 列表头版式一条都没收到 → 换「分块版式」再读一遍（H310Z10004.XLS 的「カメラ」表就是这种：
            //    ① 枠の種類 → 追加部品セット（ 部品コード ）→ 品種 × 追加対応特注寸法 の入れ子）。
            //    5 列を探す読み方では、この版式は絶対に 1 条も取れない。
            if (entries.Count == 0)
            {
                foreach (var sheet in targets)
                {
                    int before = entries.Count;
                    CollectBlockEntries(sheet.Value, fileName, drawingNumber, sheet.Key, entries);

                    if (entries.Count > before)
                    {
                        o.Log("[INFO] 特注品.json：" + fileName + " 的「" + sheet.Key + "」表（分块版式）→ "
                              + (entries.Count - before) + " 条明细。");
                    }
                }
            }

            // ⑤ AI 判定与补足（--tz-ai 才走）：规则看不懂版式时让 AI 看一遍。
            //    Fallback = 规则一条都没收到才调（省钱）；Always = 每张目标表都复核（补齐规则漏掉的明细）。
            if (ai != null && aiStats != null && ai.Mode != TzAiMode.Off)
            {
                List<KeyValuePair<string, List<string[]>>> aiTargets = null;

                if (ai.Mode == TzAiMode.Always)
                {
                    aiTargets = targets.Count > 0 ? targets : sheets;
                }
                else if (entries.Count == 0)
                {
                    // 规则一条都没收到：AI 也只看 targets（工作簿里有「カメラ」表就只读这一页 ——
                    // 其余表是 _表題入力 这类输入表，送 AI 也只会把 図番欄 / 承認者名欄 当成部品明细）
                    aiTargets = new List<KeyValuePair<string, List<string[]>>>();

                    foreach (var sheet in targets)
                    {
                        if (!ContainsSheet(aiTargets, sheet.Key))
                        {
                            aiTargets.Add(sheet);
                        }
                    }
                }

                if (aiTargets != null && aiTargets.Count > 0)
                {
                    int limit = o.TzAiMaxCallsPerFile <= 0 ? int.MaxValue : o.TzAiMaxCallsPerFile;
                    int attempted = 0;

                    foreach (var sheet in aiTargets)
                    {
                        if (attempted >= limit)
                        {
                            o.Log("[INFO] 特注品.json：" + fileName + " 要判的表超过上限（TzAiMaxCallsPerFile = "
                                  + limit + "），后面的表不再送 AI。");
                            break;
                        }

                        if (sheet.Value == null || sheet.Value.Count == 0)
                        {
                            continue;
                        }

                        attempted++;

                        var sheetStats = new TzAiStats();
                        List<TzEntry> aiRows = ai.Extract(sheet.Value, fileName, drawingNumber,
                            sheet.Key, sheetStats);
                        aiStats.MergeFrom(sheetStats);

                        if (aiRows.Count == 0)
                        {
                            continue;
                        }

                        int added = MergeAiEntries(entries, aiRows);

                        o.Log("[INFO] 特注品.json：" + fileName + " 的「" + sheet.Key + "」表：AI 判出 "
                              + aiRows.Count + " 条明细（回原表核对通过），"
                              + (added > 0 ? "补入 " + added + " 条" : "与规则结果重复，未新增")
                              + "。");
                    }
                }
            }

            // ⑥ 自适应版式：表头写的是同义列名（開発番号 / 品種 / 追加する部品セットの部品番号 のような
            //    3 列マッピング表など）、既凑不齐 5 列也不是分块版式时，按「列角色」再读一遍 ——
            //    I400Z10006.xls 的「カメラ」表靠这一层收出来。
            //    放在 AI 之后：AI 已经判出明细的表不再走这一层（自适应比 AI 松，容易把备注行当明细）。
            //    只扫 targets（有「カメラ」页就是那一页），不碰 _表題入力 这类输入表。
            if (entries.Count == 0)
            {
                foreach (var sheet in targets)
                {
                    AdaptiveStats stats;
                    int produced = CollectAdaptiveEntries(sheet.Value, fileName, drawingNumber, sheet.Key,
                                                          entries, out stats);

                    if (produced > 0)
                    {
                        o.Log("[INFO] 特注品.json：" + fileName + " 的「" + sheet.Key + "」表（自适应版式）→ "
                              + produced + " 条明细"
                              + (stats.SkippedVarietyOnly > 0
                                     ? "（另有 " + stats.SkippedVarietyOnly
                                       + " 行只有品種、上面也没有可沿用的部品コード → 没有追加部品セット，跳过）"
                                     : string.Empty)
                              + (stats.StrippedNotes > 0
                                     ? "（" + stats.StrippedNotes + " 条的 部品コード 末尾带注記 → 已剥掉）"
                                     : string.Empty)
                              + "。");
                    }
                }
            }

            if (entries.Count == 0 && !string.IsNullOrWhiteSpace(dumpDirectory))
                DumpSheetsForDiagnosis(dumpDirectory, fileName, targets, o);
            return entries;
        }

        /// <summary>目标表列表里有没有这张表（按表名，区分大小写）。</summary>
        private static bool ContainsSheet(List<KeyValuePair<string, List<string[]>>> sheets, string sheetName)
        {
            foreach (var sheet in sheets)
            {
                if (string.Equals(sheet.Key, sheetName, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 把 AI 判出的明细并入规则结果：以「表名 + 行号 + 品種 + 追加対応特注寸法」为键去重，
        /// 规则已经有的不重复加。返回实际新增的条数。
        /// </summary>
        private static int MergeAiEntries(List<TzEntry> entries, List<TzEntry> aiRows)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (TzEntry entry in entries)
            {
                seen.Add(BuildEntryKey(entry));
            }

            int added = 0;

            foreach (TzEntry entry in aiRows)
            {
                if (seen.Add(BuildEntryKey(entry)))
                {
                    entries.Add(entry);
                    added++;
                }
            }

            return added;
        }

        /// <summary>去重键：表名 + 行号 + 品種 + 追加対応特注寸法（都归一化）。</summary>
        private static string BuildEntryKey(TzEntry entry)
        {
            return CsvFile.Normalize(entry.Sheet) + "|"
                   + entry.Row.ToString(CultureInfo.InvariantCulture) + "|"
                   + CsvFile.Normalize(entry.Variety) + "|"
                   + CsvFile.Normalize(entry.SpecialSize);
        }

        /// <summary>取当前表名；读不到时给个 <c>表N</c> 的占位（只影响日志与 JSON 里的 sheet 字段）。</summary>
        private static string GetSheetName(IExcelDataReader reader, int index)
        {
            try
            {
                string name = reader.Name;

                if (!string.IsNullOrWhiteSpace(name))
                    return name.Trim();
            }
            catch (NotSupportedException)
            {
                // 个别格式不带表名：用占位名
            }
            catch (InvalidOperationException)
            {
                // 同上
            }

            return "表" + index.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 表名归一化后等于「カメラ」即认为是要读的那张表；
        /// <paramref name="allowPartial"/> = true 时「カメラ表」「カメラ部品表」这种也算。
        /// </summary>
        private static bool IsPreferredSheet(string sheetName, bool allowPartial)
        {
            string name = CsvFile.Normalize(sheetName);

            if (name.Length == 0)
                return false;

            if (string.Equals(name, PreferredSheetName, StringComparison.Ordinal))
                return true;

            return allowPartial
                   && name.IndexOf(PreferredSheetName, StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        /// 把当前表整张读成「行 × 列」的字符串表（空行也保留，行号才对应得上 Excel 的行号）。
        /// 单个格子读失败（损坏单元格）只让那一格变成空串，不打断整张表。
        /// 读完把纵向合并单元格摊平（见 <see cref="ExpandMergedCells"/>）。
        /// </summary>
        private static List<string[]> ReadSheet(IExcelDataReader reader)
        {
            var rows = new List<string[]>();

            while (reader.Read())
            {
                int count = reader.FieldCount;
                var row = new string[count];

                for (int c = 0; c < count; c++)
                {
                    object value;

                    try
                    {
                        value = reader.GetValue(c);
                    }
                    catch (Exception)
                    {
                        value = null;
                    }

                    row[c] = ToText(value);
                }

                rows.Add(row);
            }

            ExpandMergedCells(reader, rows);

            return rows;
        }

        /// <summary>
        /// 合并单元格摊平：Excel 的合并格只有左上角那一格有值，其余格读出来都是空。
        /// <c>部品コード</c> / <c>品種</c> 一格跨多行的合并，意思就是这一段每一行都是那个值
        /// （<c>I400Z10006.xls</c> 的「カメラ」表：部品番号 <c>MZC337</c> 一格盖 13 行、
        /// <c>MZC□338</c> 一格盖 2 行，不摊平续行看起来就是「部品コード 为空」）——
        /// 这里把最上面那格的值填回整段，下游按行读就跟 Excel 上看到的一样。
        /// <para>
        /// 只摊平<strong>单列纵向</strong>的合并（<c>FromColumn == ToColumn</c> 且跨行）：
        /// 横向合并摊平会把左边那格的文字复制进右边的列（部品名跑进 追加対応特注寸法），
        /// 而且按列读的时候左上角那格本来就读得到，横着的不需要动。续行本来有值的也不覆盖。
        /// </para>
        /// </summary>
        private static void ExpandMergedCells(IExcelDataReader reader, List<string[]> rows)
        {
            if (rows == null || rows.Count == 0)
                return;

            CellRange[] merges;

            try
            {
                merges = reader.MergeCells;
            }
            catch (NotSupportedException)
            {
                return;     // 这种格式不报合并单元格信息：按读到的值用就行
            }
            catch (InvalidOperationException)
            {
                return;
            }

            if (merges == null || merges.Length == 0)
                return;

            foreach (CellRange range in merges)
            {
                if (range.FromColumn != range.ToColumn || range.ToRow <= range.FromRow)
                    continue;       // 横向合并 / 只有一格：不摊平

                if (range.FromRow < 0 || range.FromRow >= rows.Count)
                    continue;

                int column = range.FromColumn;
                string[] top = rows[range.FromRow];

                if (top == null || column < 0 || column >= top.Length)
                    continue;

                string value = top[column];

                if (string.IsNullOrEmpty(CsvFile.Normalize(value)))
                    continue;

                int last = Math.Min(range.ToRow, rows.Count - 1);

                for (int r = range.FromRow + 1; r <= last; r++)
                {
                    string[] line = rows[r];

                    if (line == null || column >= line.Length)
                        continue;

                    if (string.IsNullOrEmpty(CsvFile.Normalize(line[column])))
                        line[column] = value;
                }
            }
        }

        /// <summary>
        /// 单元格值 → 文本：字符串原样，数字去掉多余的 <c>.0</c>（員数 1 不写成 1.0），
        /// 日期写成 <c>yyyy-MM-dd</c>。用不变文化格式化，不受系统区域设置影响。
        /// </summary>
        private static string ToText(object value)
        {
            if (value == null)
                return string.Empty;

            string text = value as string;

            if (text != null)
                return text;

            if (value is bool)
                return ((bool)value) ? "TRUE" : "FALSE";

            if (value is DateTime)
                return ((DateTime)value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            if (value is double || value is float || value is decimal)
            {
                double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);

                if (Math.Abs(number - Math.Round(number)) < 1e-9)
                    return ((long)Math.Round(number)).ToString(CultureInfo.InvariantCulture);

                return number.ToString("0.########", CultureInfo.InvariantCulture);
            }

            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        // ── 认表头 / 收明细 ───────────────────────────────────────────────────

        /// <summary>
        /// 在一张表里找出所有「5 列部品表」的块，把明细追加进 <paramref name="output"/>。
        /// 每块 = 表头（可能拆成 2~3 行）+ 若干明细行；块与块之间允许夹空行 / 表题。
        /// </summary>
        private static void CollectEntries(
            List<string[]> grid,
            string fileName,
            string drawingNumber,
            string sheetName,
            List<TzEntry> output)
        {
            if (grid == null || grid.Count == 0)
                return;

            int row = 0;

            while (row < grid.Count)
            {
                int[] columns;
                int headerRows;

                if (!TryFindHeader(grid, row, out columns, out headerRows))
                {
                    row++;      // 不是表头行：往下挪一行继续找（表题 / 变更履歴 / 备注都靠这个跳过）
                    continue;
                }

                int cursor = row + headerRows;
                string lastVariety = string.Empty;
                string lastDevelopment = string.Empty;

                // 員数 是可选的第六列：表头里有「員数 / 数量 / 入数 / 個数」就取，没有就留空
                int quantityColumn = FindQuantityColumn(grid, row, headerRows, columns);

                // 開発番号 是可选的第七列：表头里有「開発番号」就取，没有就留空
                int developmentColumn = FindDevelopmentNumberColumn(grid, row, headerRows, columns,
                                                                    quantityColumn);

                while (cursor < grid.Count)
                {
                    string[] line = grid[cursor];

                    if (CsvFile.IsEmptyRow(line))
                        break;      // 空行：这一块到此为止

                    int[] again;
                    int againRows;

                    if (TryFindHeader(grid, cursor, out again, out againRows))
                        break;      // 表头又出现一次 → 新的一块，交回外层重新认

                    string partName = Cell(line, columns[1]);
                    string partCode = Cell(line, columns[3]);

                    // 既没有部品名也没有部品コード：合计行 / 备注行 / 表尾，收块
                    if (string.IsNullOrEmpty(CsvFile.Normalize(partName))
                        && string.IsNullOrEmpty(CsvFile.Normalize(partCode)))
                    {
                        break;
                    }

                    string variety = Cell(line, columns[0]);

                    // 品種 是纵向合并单元格：续行的品種格是空的，沿用上一行的值
                    if (string.IsNullOrEmpty(CsvFile.Normalize(variety)))
                        variety = lastVariety;
                    else
                        lastVariety = variety;

                    string development = Cell(line, developmentColumn);

                    // 開発番号 も同じ（縦結合セルの続き行は上の値を使う）
                    if (string.IsNullOrEmpty(CsvFile.Normalize(development)))
                        development = lastDevelopment;
                    else
                        lastDevelopment = development;

                    output.Add(new TzEntry
                    {
                        File          = fileName,
                        DrawingNumber = drawingNumber,
                        Sheet         = sheetName,
                        Row           = cursor + 1,     // 1 起，与 Excel 左边那列行号一致
                        Variety       = variety,
                        PartName      = partName,
                        FrameKind     = Cell(line, columns[2]),
                        PartCode      = partCode,
                        Quantity      = Cell(line, quantityColumn),
                        SpecialSize   = Cell(line, columns[4]),
                        DevelopmentNumber = development,
                        Source        = SourceRule
                    });

                    cursor++;
                }

                // cursor 一定大于 row（至少跨过表头），这里再兜一次底，避免原地打转
                row = Math.Max(cursor, row + 1);
            }
        }

        // ── 分块版式（「カメラ」表的另一种写法） ─────────────────────────────

        /// <summary>
        /// 按「分块版式」收明细 —— <c>H310Z10004.XLS</c> 的「カメラ」表就是这种：見出しは 5 列そろっておらず、
        /// 枠の種類ごとに次のような入れ子で書かれている（1 ブロックに左右 2 組が並ぶこともある）：
        /// <code>
        /// ① 三方枠
        ///   追加部品セット ： 片引戸用部品セット（ MZA674 ）
        ///   品種          追加対応特注寸法            品種          追加対応特注寸法
        ///   片引戸        2199  ≦Ｗ                   引違戸２枚建  2199  ≦Ｗ
        ///   片引戸２枚建  3549  ≦Ｗ                   引違戸３枚建  3549  ≦Ｗ
        /// </code>
        /// 読み方：
        /// <list type="number">
        ///   <item>行のどこかに「追加部品セット」を含む行 → <c>部品名</c>（括弧の前）と
        ///         <c>部品コード</c>（括弧の中）を取り、以後の明細に効かせる；</item>
        ///   <item>同じ行に「品種」と「追加対応特注寸法」が並ぶ行 → そこから下が明細。
        ///         「品種」の右隣から次の「品種」の手前までを<em>その組の</em>特注寸法とみなす
        ///         （寸法値と <c>≦Ｗ</c> のような条件が 2 列に分かれているので空白で繋いで 1 つにする）；</item>
        ///   <item>唯一の文字が短い見出しの行（<c>① 三方枠</c> / <c>② フラット下レール</c>）→
        ///         それを <c>枠区分</c> として覚える（丸数字と前後の空白は落とす）；</item>
        ///   <item>明細行の品種が全組で空になったら（<c>※…</c> / <c>注）…</c> の注記行）そのブロックは終わり。</item>
        /// </list>
        /// </summary>
        private static void CollectBlockEntries(
            List<string[]> grid,
            string fileName,
            string drawingNumber,
            string sheetName,
            List<TzEntry> output)
        {
            if (grid == null || grid.Count == 0)
                return;

            string frameKind = string.Empty;    // 枠区分（块标题）
            string partName = string.Empty;     // 部品名（追加部品セット の名前）
            string partCode = string.Empty;     // 部品コード（括弧の中の番号）

            int row = 0;

            while (row < grid.Count)
            {
                string[] line = grid[row];

                if (line == null)
                {
                    row++;
                    continue;
                }

                // ① 追加部品セット 行：部品名 / 部品コード を更新（块标题より先に判定する）
                string newName, newCode;

                if (TryParsePartSet(line, out newName, out newCode))
                {
                    partName = newName;
                    partCode = newCode;
                    row++;
                    continue;
                }

                // ② 「品種」＋「追加対応特注寸法」が並ぶ行 = 明細の見出し
                int[] groups;

                if (TryFindVarietyGroups(line, out groups))
                {
                    // 見出し行に「員数」列があれば、その組の明細から拾う（無ければ全部空）
                    int[] quantityColumns = FindGroupQuantityColumns(line, groups);

                    row = CollectVarietyRows(grid, row + 1, groups, quantityColumns, fileName, drawingNumber,
                                             sheetName, frameKind, partName, partCode, output);
                    continue;
                }

                // ③ 短い見出しだけの行 = 块标题（枠区分）
                string title;

                if (TryGetBlockTitle(line, out title))
                    frameKind = title;

                row++;
            }
        }

        /// <summary>
        /// 从「品種 / 追加対応特注寸法」見出し行的下一行起收明细，返回「下一处该继续扫的行号」。
        /// 一行里并排 2 组时（<paramref name="groups"/> 是各组「品種」的列下标）逐组展开成一条明细。
        /// <paramref name="quantityColumns"/> 与 <paramref name="groups"/> 一一对应：
        /// 各组自己的「員数」列下标（-1 = 没有），该格不进 追加対応特注寸法。
        /// </summary>
        private static int CollectVarietyRows(
            List<string[]> grid,
            int startRow,
            int[] groups,
            int[] quantityColumns,
            string fileName,
            string drawingNumber,
            string sheetName,
            string frameKind,
            string partName,
            string partCode,
            List<TzEntry> output)
        {
            int row = startRow;

            while (row < grid.Count)
            {
                string[] line = grid[row];

                if (line == null || CsvFile.IsEmptyRow(line))
                    break;      // 空行：这一块到此为止

                string title;

                if (TryGetBlockTitle(line, out title))
                    break;      // 下一块的見出し（枠区分）→ 交回外层

                string setName, setCode;

                if (TryParsePartSet(line, out setName, out setCode))
                    break;      // 下一个追加部品セット → 交回外层

                int[] again;

                if (TryFindVarietyGroups(line, out again))
                    break;      // 又出现一行見出し → 交回外层

                int produced = 0;

                for (int g = 0; g < groups.Length; g++)
                {
                    string variety = Cell(line, groups[g]);

                    // 左右两组条数不一样：这一行上那一组本来就是空的，跳过
                    if (CsvFile.Normalize(variety).Length == 0)
                        continue;

                    int from = groups[g] + 1;
                    int to = (g + 1 < groups.Length) ? groups[g + 1] : line.Length;
                    int quantityColumn = (quantityColumns != null && g < quantityColumns.Length)
                        ? quantityColumns[g]
                        : -1;

                    output.Add(new TzEntry
                    {
                        File          = fileName,
                        DrawingNumber = drawingNumber,
                        Sheet         = sheetName,
                        Row           = row + 1,        // 1 起，与 Excel 左边那列行号一致
                        Variety       = variety,
                        PartName      = partName,
                        FrameKind     = frameKind,
                        PartCode      = partCode,
                        Quantity      = Cell(line, quantityColumn),
                        SpecialSize   = JoinCells(line, from, to, quantityColumn),
                        DevelopmentNumber = string.Empty,
                        Source        = SourceRule
                    });

                    produced++;
                }

                if (produced == 0)
                    break;      // 品種 全空 = 注記（※… / 注）…）→ 这一块结束

                row++;
            }

            return row;
        }

        // ── 自适应版式（不认识的样式的兜底） ─────────────────────────────────

        /// <summary>
        /// 自适应版式里「列角色」的下标：顺序与 <see cref="ColumnNames"/> 一致
        /// （0 品種 / 1 部品名 / 2 枠区分 / 3 部品コード / 4 追加対応特注寸法）。
        /// </summary>
        private const int RoleVariety = 0;

        /// <summary>自适应版式：部品名 角色。</summary>
        private const int RolePartName = 1;

        /// <summary>自适应版式：枠区分 角色。</summary>
        private const int RoleFrame = 2;

        /// <summary>自适应版式：部品コード 角色。</summary>
        private const int RolePartCode = 3;

        /// <summary>自适应版式：追加対応特注寸法 角色。</summary>
        private const int RoleSpecialSize = 4;

        /// <summary>
        /// 自适应版式：每个「列角色」认哪些列名写法（组内长的写法排在前面，与 <see cref="HeaderNames"/>
        /// 同一套约定）。表头写着 品名 / 品番 / 特注内容 这种同义写法时，「5 列标题」那一层永远凑不齐，
        /// 这一层就是给它兜底的。
        /// 型式 / 型番 只放进 部品コード 一组：放两处会让 品種 列与 部品コード 列抢同一格。
        /// </summary>
        private static readonly string[][] AdaptiveAliases =
        {
            new[] { "品種", "タイプ", "種類", "シリーズ" },
            new[] { "部品名称", "部品名", "部材名", "品名", "名称" },
            new[] { "枠区分", "枠の種類", "区分", "グループ" },
            new[] { "部品コード", "部品番号", "部品NO", "品番", "型番", "型式", "コード" },
            new[] { "追加対応特注寸法", "特注寸法", "特注内容", "追加対応", "特注", "寸法", "備考" }
        };

        /// <summary>自适应版式里明细格最多多少字（更长的当注記 / 说明文，不当部品名・部品コード）。</summary>
        private const int AdaptiveCellMaxLength = 60;

        /// <summary>
        /// 「整格等于列名」比「含列名」优先的加权值：比任何列名的字数都大，
        /// 所以 <c>枠の種類</c>（整格 4 字，归 枠区分）不会被 品種 组的 <c>種類</c>（含 2 字）抢走。
        /// </summary>
        private const int AdaptiveExactMatch = 1000;

        /// <summary>
        /// 自适应版式读一张表的统计（日志用，本身不影响输出）。
        /// </summary>
        private sealed class AdaptiveStats
        {
            /// <summary>
            /// 只有 品種、部品名 / 部品コード / 特注寸法 全空的行数 —— 而且上面还没有可沿用的 部品コード
            /// （第一条明细之前的那几行）时，这种行没有追加部品セット，不算特注明细。
            /// </summary>
            public int SkippedVarietyOnly;

            /// <summary>部品コード 末尾带注記（<c>MZC□338（注２）</c> 这种）、已被剥掉的行数。</summary>
            public int StrippedNotes;
        }

        /// <summary>
        /// 自适应版式：按「列角色」收明细 —— 给「表头写的是同义列名」的样式兜底。
        ///
        /// 典型就是 <c>I400Z10006.xls</c> 的「カメラ」表：3 列マッピング表
        /// <code>
        /// 開発番号   品種                     追加する部品セットの部品番号
        /// I400/I402  室内ドア 【NC】           MZC337
        /// I401       室内ドア 【C付】
        /// I404       ランマ付ドア 【NC】
        /// …
        /// H101       クローゼットドア 開き戸 【NC】 MZC□338（注２）
        /// </code>
        /// 表头里「品種」「…部品番号」两列按列角色认，「開発番号」列按可选列（<see cref="DevelopmentNumberKeyword"/>）
        /// 单独取（同一行の 開発番号 をそのまま <c>特注品.json</c> の <c>開発番号</c> に写す）。
        /// 部品番号 一格盖着好几行（合并单元格 / 续行没写）：<c>MZC337</c> 盖 R3~R15（13 行）、
        /// <c>MZC□338（注２）</c> 盖 R16~R17（2 行）—— 续行沿用上一行的 <c>部品コード</c>，
        /// 15 行明细全部收下（没摊平的合并格由 <see cref="ExpandMergedCells"/> 摊平，
        /// 报告里没写合并的续行也按「沿用上一行」处理）。
        ///
        /// 认表头：一行（或上下 2~3 行）里至少认出 2 个列角色，且其中必须有 部品名 或 部品コード ——
        /// 只有「寸法 / 備考」两个词的行不当表头，否则任何一张说明表都会被当成部品表；
        /// 表头不能从空行开始（上空行 + 表头 + 首行明细 会被拼成 3 行表头，首行明细就丢了）。
        ///
        /// 收明细：空行 / 表头又出现一次 / 注記行（<c>※…</c>、<c>注）…</c>、带句読点的说明文、
        /// 超过 <see cref="AdaptiveCellMaxLength"/> 字）/ 品種・部品名・部品コード 三格全空 就收这一块；
        /// 品種 是纵向合并单元格时沿用上一行的值（与 5 列版式同一套做法）。
        /// 只有 品種、其余列全空、而且上面还没有可沿用的 部品コード 的行跳过并计数
        /// （记成明细会让下游以为这个 品種 是特注却拿不到品番）；
        /// 部品コード 末尾的注記（<c>（注２）</c>）剥掉，留下能对上的品番。
        /// </summary>
        /// <returns>这次收了几条明细。</returns>
        private static int CollectAdaptiveEntries(
            List<string[]> grid,
            string fileName,
            string drawingNumber,
            string sheetName,
            List<TzEntry> output,
            out AdaptiveStats stats)
        {
            stats = new AdaptiveStats();

            if (grid == null || grid.Count == 0 || output == null)
                return 0;

            int produced = 0;
            int row = 0;

            while (row < grid.Count)
            {
                int[] columns;
                int headerRows;

                if (!TryFindAdaptiveHeader(grid, row, out columns, out headerRows))
                {
                    row++;      // 不是表头行：往下挪一行继续找
                    continue;
                }

                int cursor = row + headerRows;
                string lastVariety = string.Empty;
                string lastPartCode = string.Empty;
                string lastDevelopment = string.Empty;

                // 員数 是可选的第六列：表头里有「員数 / 数量 / 入数 / 個数」就取，没有就留空
                int quantityColumn = FindQuantityColumn(grid, row, headerRows, columns);

                // 開発番号 是可选的第七列：表头里有「開発番号」就取，没有就留空
                // （I400Z10006.xls の「カメラ」表は 開発番号 / 品種 / …部品番号 の 3 列。
                //  5 列版式と同じく、縦結合セルの続き行は上の値を使う）
                int developmentColumn = FindDevelopmentNumberColumn(grid, row, headerRows, columns,
                                                                    quantityColumn);

                while (cursor < grid.Count)
                {
                    string[] line = grid[cursor];

                    if (line == null || CsvFile.IsEmptyRow(line))
                        break;      // 空行：这一块到此为止

                    int[] again;
                    int againRows;

                    if (TryFindAdaptiveHeader(grid, cursor, out again, out againRows))
                        break;      // 表头又出现一次 → 新的一块，交回外层重新认

                    string partName = Cell(line, columns[RolePartName]);
                    string rawCode = Cell(line, columns[RolePartCode]);

                    // 部品コード 是纵向合并单元格（或续行没写）：续行沿用上一行的值 ——
                    // I400Z10006 的「カメラ」表 部品番号 一格盖 13 行（MZC337）/ 2 行（MZC□338），
                    // 读出来只有最上面那行有值，不沿用就只剩 2 条明细（应为 15 条）
                    if (CsvFile.Normalize(rawCode).Length == 0)
                        rawCode = lastPartCode;
                    else
                        lastPartCode = rawCode;

                    string partCode = StripTrailingNote(rawCode);
                    string specialSize = Cell(line, columns[RoleSpecialSize]);
                    string variety = Cell(line, columns[RoleVariety]);

                    if (partCode.Length != rawCode.Length)
                        stats.StrippedNotes++;

                    if (IsAdaptiveNote(partName) || IsAdaptiveNote(partCode))
                        break;      // 注記行（※… / 注）… / 长说明文）：这一块到此为止

                    // 品種 / 部品名 / 部品コード 三格全空：合计行 / 备注行 / 表尾
                    if (string.IsNullOrEmpty(CsvFile.Normalize(variety))
                        && string.IsNullOrEmpty(CsvFile.Normalize(partName))
                        && string.IsNullOrEmpty(CsvFile.Normalize(partCode)))
                    {
                        break;
                    }

                    // 品種 是纵向合并单元格：续行的品種格是空的，沿用上一行的值
                    if (string.IsNullOrEmpty(CsvFile.Normalize(variety)))
                        variety = lastVariety;
                    else
                        lastVariety = variety;

                    string development = Cell(line, developmentColumn);

                    // 開発番号 も同じ（縦結合セルの続き行は上の値を使う）
                    if (string.IsNullOrEmpty(CsvFile.Normalize(development)))
                        development = lastDevelopment;
                    else
                        lastDevelopment = development;

                    // 只有 品種、其余列全空、而且上面还没有可沿用的 部品コード = 这个 品種 没有追加部品セット
                    // → 不算特注明细，跳过（部品コード 有值的续行已经在上面的沿用里拿到了品番，走不到这里）
                    if (string.IsNullOrEmpty(CsvFile.Normalize(partName))
                        && string.IsNullOrEmpty(CsvFile.Normalize(partCode))
                        && string.IsNullOrEmpty(CsvFile.Normalize(specialSize)))
                    {
                        stats.SkippedVarietyOnly++;
                        cursor++;
                        continue;
                    }

                    output.Add(new TzEntry
                    {
                        File          = fileName,
                        DrawingNumber = drawingNumber,
                        Sheet         = sheetName,
                        Row           = cursor + 1,     // 1 起，与 Excel 左边那列行号一致
                        Variety       = variety,
                        PartName      = partName,
                        FrameKind     = Cell(line, columns[RoleFrame]),
                        PartCode      = partCode,
                        Quantity      = Cell(line, quantityColumn),
                        SpecialSize   = specialSize,
                        DevelopmentNumber = development,
                        Source        = SourceAdaptive
                    });

                    produced++;
                    cursor++;
                }

                // cursor 一定大于 row（至少跨过表头），这里再兜一次底，避免原地打转
                row = Math.Max(cursor, row + 1);
            }

            return produced;
        }

        /// <summary>
        /// 去掉 部品コード 末尾的注記段：<c>MZC□338（注２）</c> → <c>MZC□338</c>
        /// （<c>（注２）</c> 是注記编号，不是品番的一部分，留着下游按品番匹配就对不上）。
        /// 只剥**末尾整个括号段**、且剥完还有剩下的；<c>2H100</c> / <c>TJ-3086</c> 这类不受影响。
        /// </summary>
        private static string StripTrailingNote(string code)
        {
            string text = (code ?? string.Empty).Trim();

            while (text.Length > 1)
            {
                char last = text[text.Length - 1];
                char open = last == '）' ? '（' : (last == ')' ? '(' : '\0');

                if (open == '\0')
                    break;

                int at = text.LastIndexOf(open);

                if (at <= 0)
                    break;      // 括号在开头 / 没有配对：不是注記段

                string head = text.Substring(0, at).Trim();

                if (head.Length == 0)
                    break;

                text = head;
            }

            return text;
        }

        /// <summary>
        /// 自适应版式的表头：从 <paramref name="startRow"/> 起，一行或上下 1~3 行里
        /// 认出的「列角色」最多、且至少 2 个、其中必须有 部品名 或 部品コード 的那个位置。
        /// 先按「整格等于列名」认，认出的角色不够多时再放宽到「含列名」（表头写成
        /// <c>部品名（規格）</c> 那种）。同一格不会被两个角色抢走。
        /// </summary>
        /// <param name="columns">找到时：5 个角色各自的列下标（没认到的为 -1）。</param>
        /// <param name="height">找到时：表头占了几行（1~<see cref="MaxHeaderRows"/>）。</param>
        private static bool TryFindAdaptiveHeader(
            List<string[]> grid,
            int startRow,
            out int[] columns,
            out int height)
        {
            columns = null;
            height = 0;

            if (startRow < 0 || startRow >= grid.Count)
                return false;

            // 表头不能从空行开始：上空行 + 表头行 + 首行明细 会被拼成「2~3 行表头」，
            // 首行明细就跟着表头一起被吞掉（I400Z10006 的「カメラ」表上面就有一行空格）
            string[] firstLine = grid[startRow];

            if (firstLine == null || CsvFile.IsEmptyRow(firstLine))
                return false;

            int[] best = null;
            int bestHeight = 0;
            int bestScore = 0;

            for (int h = 1; h <= MaxHeaderRows; h++)
            {
                if (startRow + h > grid.Count)
                    break;

                for (int pass = 0; pass <= 1; pass++)
                {
                    // 表头拆成上下两行时，最后一行自己也必须有列名 ——
                    // 否则就是把下面那条明细行一起当成了表头，明细会少收一条
                    if (h > 1 && !HasAdaptiveRoleInRow(grid, startRow + h - 1, pass == 1))
                        continue;

                    int[] found = MatchAdaptiveHeaderCells(grid, startRow, h, pass == 1);
                    int score = CountAdaptiveRoles(found);

                    if (score < 2 || score <= bestScore)
                        continue;       // 角色太少，或不如已经找到的那个

                    // 没有「认人的那一列」（部品名 / 部品コード）的行不算表头
                    if (found[RolePartName] < 0 && found[RolePartCode] < 0)
                        continue;

                    best = found;
                    bestHeight = h;
                    bestScore = score;
                }
            }

            if (best == null)
                return false;

            columns = best;
            height = bestHeight;
            return true;
        }

        /// <summary>
        /// 这一行自己能不能认出至少一个列角色 —— 表头被拆成上下两行时用来确认「第二行确实也是表头」，
        /// 否则会把表头下面那条明细行一起吞进表头（明细少一条、行号也对不上）。
        /// </summary>
        private static bool HasAdaptiveRoleInRow(List<string[]> grid, int row, bool allowPartial)
        {
            if (row < 0 || row >= grid.Count)
                return false;

            return CountAdaptiveRoles(MatchAdaptiveHeaderCells(grid, row, 1, allowPartial)) > 0;
        }

        /// <summary>
        /// 在 <paramref name="height"/> 行里按列名同义词认角色：返回 5 个角色各自的列下标（没认到的为 -1）。
        /// <paramref name="allowPartial"/> = true 时「含列名」也算命中（整格相等那遍认不齐时才用）。
        /// </summary>
        private static int[] MatchAdaptiveHeaderCells(
            List<string[]> grid,
            int startRow,
            int height,
            bool allowPartial)
        {
            var found = new int[AdaptiveAliases.Length];

            for (int i = 0; i < found.Length; i++)
                found[i] = -1;

            for (int h = 0; h < height; h++)
            {
                if (startRow + h >= grid.Count)
                    break;

                string[] line = grid[startRow + h];

                if (line == null)
                    continue;

                for (int c = 0; c < line.Length; c++)
                {
                    string cell = CsvFile.Normalize(line[c]);

                    if (cell.Length == 0 || IsAdaptiveColumnUsed(found, c))
                        continue;

                    int bestRole = -1;
                    int bestMatch = 0;

                    for (int role = 0; role < AdaptiveAliases.Length; role++)
                    {
                        if (found[role] >= 0)
                            continue;       // 这个角色已经有列了

                        int match = AdaptiveColumnNameMatch(cell, AdaptiveAliases[role], allowPartial);

                        if (match > bestMatch)
                        {
                            bestMatch = match;
                            bestRole = role;
                        }
                    }

                    // 一格只归一个角色：归「命中最长」的那个（整格相等再优先）
                    if (bestRole >= 0)
                        found[bestRole] = c;
                }
            }

            return found;
        }

        /// <summary>
        /// 这一格和这个角色的列名有多像：整格相等 = <see cref="AdaptiveExactMatch"/> + 字数（最优先），
        /// 含列名 = 命中的词的字数，0 = 不像（<paramref name="allowPartial"/> = false 时只认整格相等）。
        /// 用「命中词的字数」而不是「先到先得」：<c>枠の種類</c> 要归 枠区分（4 字），不能归 品種（2 字）。
        /// </summary>
        private static int AdaptiveColumnNameMatch(string normalizedCell, string[] aliases, bool allowPartial)
        {
            if (normalizedCell.Length == 0)
                return 0;

            int best = 0;

            foreach (string alias in aliases)
            {
                string key = CsvFile.Normalize(alias);

                if (key.Length == 0)
                    continue;

                if (string.Equals(normalizedCell, key, StringComparison.Ordinal))
                {
                    if (AdaptiveExactMatch + key.Length > best)
                        best = AdaptiveExactMatch + key.Length;

                    continue;
                }

                // 「含列名」只在后半段用（整格相等那遍认不齐时才放宽），且不能比整格相等更优先
                if (allowPartial
                    && normalizedCell.Length > key.Length
                    && normalizedCell.IndexOf(key, StringComparison.Ordinal) >= 0
                    && key.Length > best)
                {
                    best = key.Length;
                }
            }

            return best;
        }

        /// <summary>这一列已经被别的角色占了（一个格不能同时是 品種 又是 部品コード）。</summary>
        private static bool IsAdaptiveColumnUsed(int[] found, int column)
        {
            for (int i = 0; i < found.Length; i++)
            {
                if (found[i] == column)
                    return true;
            }

            return false;
        }

        /// <summary>认出了几个列角色。</summary>
        private static int CountAdaptiveRoles(int[] found)
        {
            int count = 0;

            for (int i = 0; i < found.Length; i++)
            {
                if (found[i] >= 0)
                    count++;
            }

            return count;
        }

        /// <summary>
        /// 自适应版式里「这一格是注記，不是部品名 / 部品コード」：<c>※…</c> / <c>注）…</c> 开头、
        /// 带句点（<c>。</c>）的说明文、或超过 <see cref="AdaptiveCellMaxLength"/> 字的长文。
        /// </summary>
        private static bool IsAdaptiveNote(string text)
        {
            string cell = CsvFile.Normalize(text);

            if (cell.Length == 0)
                return false;

            if (cell.Length > AdaptiveCellMaxLength)
                return true;

            return cell.StartsWith("※", StringComparison.Ordinal)
                   || cell.StartsWith("注", StringComparison.Ordinal)
                   || cell.IndexOf('。') >= 0;
        }

        // ── 分块版式的辅助方法（接着往下：見出し / 追加部品セット / 块标题） ──────

        /// <summary>
        /// 找「品種」明细見出し：同一行里至少有一个 <c>品種</c>，且还有 <c>追加対応特注寸法</c>
        /// （含「以列名开头」的写法）。同一行并排 2 组时返回 2 个列下标（左边那组在前）。
        /// </summary>
        private static bool TryFindVarietyGroups(string[] line, out int[] groups)
        {
            groups = null;

            if (line == null)
                return false;

            var found = new List<int>();
            bool hasSpecialSize = false;

            for (int c = 0; c < line.Length; c++)
            {
                string cell = CsvFile.Normalize(line[c]);

                if (cell.Length == 0)
                    continue;

                if (IsColumnName(cell, VarietyKeyword, 1))
                    found.Add(c);
                else if (IsColumnName(cell, SpecialSizeKeyword, 1))
                    hasSpecialSize = true;
            }

            if (found.Count == 0 || !hasSpecialSize)
                return false;

            groups = found.ToArray();
            return true;
        }

        /// <summary>
        /// 「追加部品セット ： 片引戸用部品セット（ MZA674 ）」这种行 → 部品名 / 部品コード。
        /// 部品コードは括弧（全角 / 半角どちらでも）の中、部品名は括弧の手前。
        /// </summary>
        private static bool TryParsePartSet(string[] line, out string partName, out string partCode)
        {
            partName = string.Empty;
            partCode = string.Empty;

            if (line == null)
                return false;

            for (int c = 0; c < line.Length; c++)
            {
                string cell = Cell(line, c);
                int key = cell.IndexOf(PartSetKeyword, StringComparison.Ordinal);

                if (key < 0)
                    continue;

                string rest = cell.Substring(key + PartSetKeyword.Length);
                rest = rest.TrimStart('：', ':', ' ', '\u3000', '＝', '=').Trim();

                int open = rest.IndexOfAny(new[] { '（', '(' });
                string name = rest;
                string code = string.Empty;

                if (open >= 0)
                {
                    name = rest.Substring(0, open).Trim();

                    string tail = rest.Substring(open + 1);
                    int close = tail.IndexOfAny(new[] { '）', ')' });

                    if (close >= 0)
                        tail = tail.Substring(0, close);

                    code = CsvFile.Normalize(tail);     // 括弧の中の前後の空白は落とす
                }

                partName = name;
                partCode = code;
                return true;
            }

            return false;
        }

        /// <summary>
        /// 「① 三方枠」「② フラット下レール」那种：整行只有一个格子有字、字数不多、不是注記 →
        /// 当块标题（= 枠区分），返回去掉前导丸数字与空白后的文字（<c>① 三方枠</c> → <c>三方枠</c>）。
        /// </summary>
        private static bool TryGetBlockTitle(string[] line, out string title)
        {
            title = string.Empty;

            if (line == null)
                return false;

            string only = null;
            int count = 0;

            for (int c = 0; c < line.Length; c++)
            {
                string cell = Cell(line, c);

                if (cell.Length == 0)
                    continue;

                only = cell;
                count++;

                if (count > 1)
                    return false;       // 2 格以上有字：明细行 / 表头行，不是块标题
            }

            if (only == null || only.Length > BlockTitleMaxLength)
                return false;

            if (only.IndexOf(PartSetKeyword, StringComparison.Ordinal) >= 0)
                return false;

            // 注記行（「※…」「注）…」「1．…。」以及带句読点的说明文）不是标题
            if (only.StartsWith("※", StringComparison.Ordinal)
                || only.StartsWith("注", StringComparison.Ordinal)
                || char.IsDigit(only[0])
                || only.IndexOf('。') >= 0
                || only.IndexOf('、') >= 0)
            {
                return false;
            }

            title = StripCircledNumber(only);
            return title.Length > 0;
        }

        /// <summary>去掉块标题开头的丸数字（①〜⑳ / ⑴〜⒇ / ⒈〜⒛）与空白：「① 三方枠」→「三方枠」。</summary>
        private static string StripCircledNumber(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            int i = 0;

            while (i < text.Length)
            {
                char ch = text[i];
                bool circled = (ch >= '\u2460' && ch <= '\u2473')      // ①〜⑳
                               || (ch >= '\u2474' && ch <= '\u2487')    // ⑴〜⒇
                               || (ch >= '\u2488' && ch <= '\u249B')    // ⒈〜⒛
                               || ch == ' ' || ch == '\u3000' || ch == '\t';

                if (!circled)
                    break;

                i++;
            }

            string rest = text.Substring(i).Trim();
            return rest.Length > 0 ? rest : text.Trim();
        }

        /// <summary>把一行的 <paramref name="from"/>〜<paramref name="to"/>-1 格拼成一个字符串（空格分隔、跳过空格子）。</summary>
        private static string JoinCells(string[] line, int from, int to)
        {
            return JoinCells(line, from, to, -1);
        }

        /// <summary>
        /// 同上，但跳过 <paramref name="exclude"/> 这一列（分块版式里「員数」夹在特注寸法中间时，
        /// 不能把数量也拼进 追加対応特注寸法）。
        /// </summary>
        private static string JoinCells(string[] line, int from, int to, int exclude)
        {
            var parts = new List<string>();

            for (int c = from; c < to; c++)
            {
                if (c == exclude)
                    continue;

                string cell = Cell(line, c);

                if (cell.Length > 0)
                    parts.Add(cell);
            }

            return string.Join(" ", parts.ToArray());
        }

        /// <summary>
        /// 在表头（<paramref name="height"/> 行）里找可选的「員数」列：先按整格等于
        /// <see cref="QuantityAliases"/> 里的写法找，再放宽到以它开头（<c>員数（個）</c> 这种）；
        /// 已经属于那五列的格子（<paramref name="usedColumns"/>）不会被当成 員数。
        /// 找不到返回 -1。
        /// </summary>
        private static int FindQuantityColumn(List<string[]> grid, int startRow, int height, int[] usedColumns)
        {
            for (int pass = 0; pass <= 1; pass++)
            {
                for (int h = 0; h < height; h++)
                {
                    int row = startRow + h;

                    if (row < 0 || row >= grid.Count)
                        continue;

                    string[] line = grid[row];

                    if (line == null)
                        continue;

                    for (int c = 0; c < line.Length; c++)
                    {
                        if (IsUsedColumn(usedColumns, c))
                            continue;

                        if (MatchesQuantityAlias(CsvFile.Normalize(line[c]), pass))
                            return c;
                    }
                }
            }

            return -1;
        }

        /// <summary>
        /// 在表头（<paramref name="height"/> 行）里找可选的「開発番号」列：先按整格等于
        /// <see cref="DevelopmentNumberAliases"/> 里的写法找，再放宽到以它开头；
        /// 已经属于那五列的格子、以及 <paramref name="quantityColumn"/>（員数 列）不会被当成 開発番号。
        /// 表里没有这一列时返回 -1（= この表には開発番号がない）。
        /// </summary>
        private static int FindDevelopmentNumberColumn(List<string[]> grid, int startRow, int height,
            int[] usedColumns, int quantityColumn)
        {
            return FindOptionalColumn(grid, startRow, height, DevelopmentNumberAliases, usedColumns,
                                      quantityColumn);
        }

        /// <summary>
        /// 在表头（<paramref name="height"/> 行）里找可选的列：先按整格等于别名找（pass 0），
        /// 找不齐再放宽到以别名开头（pass 1）。已经占用的列（<paramref name="usedColumns"/> /
        /// <paramref name="otherColumn"/>）不会被认。找不到返回 -1。
        /// </summary>
        private static int FindOptionalColumn(List<string[]> grid, int startRow, int height,
            string[] aliases, int[] usedColumns, int otherColumn)
        {
            for (int pass = 0; pass <= 1; pass++)
            {
                for (int h = 0; h < height; h++)
                {
                    int row = startRow + h;

                    if (row < 0 || row >= grid.Count)
                        continue;

                    string[] line = grid[row];

                    if (line == null)
                        continue;

                    for (int c = 0; c < line.Length; c++)
                    {
                        if (c == otherColumn || IsUsedColumn(usedColumns, c))
                            continue;

                        if (MatchesOptionalAlias(CsvFile.Normalize(line[c]), aliases, pass))
                            return c;
                    }
                }
            }

            return -1;
        }

        /// <summary>
        /// 这一格是不是可选的列名：pass 0 = 整格相等，pass 1 = 以别名开头（且不止别名本身）。
        /// 英文大小写不敏感（<c>開発No</c> / <c>開発NO</c>）。
        /// </summary>
        private static bool MatchesOptionalAlias(string normalizedCell, string[] aliases, int pass)
        {
            if (normalizedCell.Length == 0 || aliases == null)
                return false;

            for (int i = 0; i < aliases.Length; i++)
            {
                string alias = aliases[i];

                if (string.Equals(normalizedCell, alias, StringComparison.OrdinalIgnoreCase))
                    return true;

                if (pass == 1 && normalizedCell.Length > alias.Length
                    && normalizedCell.StartsWith(alias, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 分块版式的見出し行里找各组的「員数」列：返回与 <paramref name="groups"/> 等长的数组，
        /// 每项是该组范围内（自家「品種」右侧到下一组「品種」之前）的員数列下标，-1 = 没有。
        /// </summary>
        private static int[] FindGroupQuantityColumns(string[] line, int[] groups)
        {
            var found = new int[groups.Length];

            for (int i = 0; i < found.Length; i++)
                found[i] = -1;

            if (line == null)
                return found;

            for (int pass = 0; pass <= 1; pass++)
            {
                for (int c = 0; c < line.Length; c++)
                {
                    if (!MatchesQuantityAlias(CsvFile.Normalize(line[c]), pass))
                        continue;

                    for (int g = 0; g < groups.Length; g++)
                    {
                        int from = groups[g] + 1;
                        int to = (g + 1 < groups.Length) ? groups[g + 1] : line.Length;

                        if (c >= from && c < to && found[g] < 0)
                        {
                            found[g] = c;
                            break;
                        }
                    }
                }
            }

            return found;
        }

        /// <summary>这一格是不是「員数」列名：pass 0 = 整格相等，pass 1 = 以别名开头（且不止别名本身）。</summary>
        private static bool MatchesQuantityAlias(string normalizedCell, int pass)
        {
            if (normalizedCell.Length == 0)
                return false;

            for (int i = 0; i < QuantityAliases.Length; i++)
            {
                string alias = QuantityAliases[i];

                if (string.Equals(normalizedCell, alias, StringComparison.Ordinal))
                    return true;

                if (pass == 1 && normalizedCell.Length > alias.Length
                    && normalizedCell.StartsWith(alias, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>这一列是否已经被那五列占用。</summary>
        private static bool IsUsedColumn(int[] usedColumns, int column)
        {
            if (usedColumns == null)
                return false;

            for (int i = 0; i < usedColumns.Length; i++)
            {
                if (usedColumns[i] == column)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// 从 <paramref name="startRow"/> 起找表头：同一行、或相邻 2~3 行拼起来能凑齐 5 个列名即算找到。
        /// 每个行数先按「整格等于列名」找，找不齐再放宽到「以列名开头」（表头写成「部品名 ： …」那种）；
        /// 表头被拆在**同一列的上下两行**时（上面「追加対応」、下面「特注寸法」），再按「同列上下拼接」找一遍。
        /// </summary>
        /// <param name="columns">找到时：5 个列名各自对应的列下标（顺序同 <see cref="ColumnNames"/>）。</param>
        /// <param name="headerRows">找到时：表头占了几行。</param>
        private static bool TryFindHeader(List<string[]> grid, int startRow, out int[] columns, out int headerRows)
        {
            columns = null;
            headerRows = 0;

            if (grid == null || startRow < 0 || startRow >= grid.Count)
                return false;

            // 明细区、备注区里不会有表头：先粗筛「这几行里出现过列名没有」，没出现就直接跳过下一行。
            // 有了这道粗筛就能整张表往下找 —— 表头上方常有表题 / 変更履歴 / 図面情報一大块，
            // 只扫前几十行会整张表漏掉（H310Z10004 那种部品表就在很靠下的位置）。
            if (!MayContainHeader(grid, startRow))
                return false;

            for (int height = 1; height <= MaxHeaderRows; height++)
            {
                if (startRow + height > grid.Count)
                    break;

                for (int pass = 0; pass < 2; pass++)
                {
                    int[] found = MatchHeaderCells(grid, startRow, height, pass);

                    if (HasColumn(found) && !HasDuplicateColumn(found))
                    {
                        columns = found;
                        headerRows = height;
                        return true;
                    }
                }

                // 表头上下拆行（同一个列名被写成两行）：按列把这几行的文字拼起来再认一遍
                if (height >= 2)
                {
                    for (int pass = 0; pass < 2; pass++)
                    {
                        int[] found = MatchHeaderColumnsJoined(grid, startRow, height, pass);

                        if (HasColumn(found) && !HasDuplicateColumn(found))
                        {
                            columns = found;
                            headerRows = height;
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        /// <summary>粗筛：<paramref name="startRow"/> 起 1~3 行里出现过任意一个列名（含前缀写法）才值得细认。</summary>
        private static bool MayContainHeader(List<string[]> grid, int startRow)
        {
            int last = Math.Min(startRow + MaxHeaderRows, grid.Count);

            for (int r = startRow; r < last; r++)
            {
                string[] line = grid[r];

                if (line == null)
                    continue;

                for (int c = 0; c < line.Length; c++)
                {
                    string cell = CsvFile.Normalize(line[c]);

                    if (cell.Length == 0)
                        continue;

                    for (int i = 0; i < ColumnNames.Length; i++)
                    {
                        if (IsColumnName(cell, ColumnNames[i], 1))
                            return true;
                    }
                }
            }

            return false;
        }

        /// <summary>按「一格认一个列名」认表头：返回 5 个列名各自的列下标（没认到的为 -1）。</summary>
        private static int[] MatchHeaderCells(List<string[]> grid, int startRow, int height, int pass)
        {
            var found = new int[ColumnNames.Length];

            for (int i = 0; i < found.Length; i++)
                found[i] = -1;

            for (int h = 0; h < height; h++)
            {
                string[] line = grid[startRow + h];

                if (line == null)
                    continue;

                for (int c = 0; c < line.Length; c++)
                {
                    string cell = CsvFile.Normalize(line[c]);

                    if (cell.Length == 0)
                        continue;

                    for (int i = 0; i < ColumnNames.Length; i++)
                    {
                        if (found[i] >= 0)
                            continue;

                        if (IsColumnName(cell, ColumnNames[i], pass))
                        {
                            found[i] = c;
                            break;
                        }
                    }
                }
            }

            return found;
        }

        /// <summary>
        /// 按「同一列上下拼起来」认表头：列名被拆成上下两行时（「部品」+「コード」、
        /// 「追加対応」+「特注寸法」）也能认到 —— 一格一格认的做法在这种版式上永远凑不齐 5 个列名。
        /// </summary>
        private static int[] MatchHeaderColumnsJoined(List<string[]> grid, int startRow, int height, int pass)
        {
            var found = new int[ColumnNames.Length];

            for (int i = 0; i < found.Length; i++)
                found[i] = -1;

            int columnCount = 0;

            for (int h = 0; h < height; h++)
            {
                string[] line = grid[startRow + h];

                if (line != null && line.Length > columnCount)
                    columnCount = line.Length;
            }

            for (int c = 0; c < columnCount; c++)
            {
                var joined = new StringBuilder();

                for (int h = 0; h < height; h++)
                {
                    string[] line = grid[startRow + h];

                    if (line == null || c >= line.Length)
                        continue;

                    joined.Append(CsvFile.Normalize(line[c]));
                }

                string cell = joined.ToString();

                if (cell.Length == 0)
                    continue;

                for (int i = 0; i < ColumnNames.Length; i++)
                {
                    if (found[i] >= 0)
                        continue;

                    if (IsColumnName(cell, ColumnNames[i], pass))
                    {
                        found[i] = c;
                        break;
                    }
                }
            }

            return found;
        }

        /// <summary>列名匹配：<paramref name="pass"/> 0 = 整格相等，1 = 以列名开头（且不止列名本身）。</summary>
        private static bool IsColumnName(string normalizedCell, string columnName, int pass)
        {
            if (string.Equals(normalizedCell, columnName, StringComparison.Ordinal))
                return true;

            if (pass == 0)
                return false;

            return normalizedCell.Length > columnName.Length
                   && normalizedCell.StartsWith(columnName, StringComparison.Ordinal);
        }

        /// <summary>5 个列名都找到了列。</summary>
        private static bool HasColumn(int[] found)
        {
            for (int i = 0; i < found.Length; i++)
            {
                if (found[i] < 0)
                    return false;
            }

            return true;
        }

        /// <summary>同一列被两个列名占着 → 不算找到（表头拆行 + 合并单元格时的误判防护）。</summary>
        private static bool HasDuplicateColumn(int[] found)
        {
            for (int i = 0; i < found.Length; i++)
            {
                for (int j = i + 1; j < found.Length; j++)
                {
                    if (found[i] == found[j])
                        return true;
                }
            }

            return false;
        }

        /// <summary>取一行的某一格（越界 / null 都当空串），并去掉首尾空白。</summary>
        private static string Cell(string[] line, int index)
        {
            if (line == null || index < 0 || index >= line.Length)
                return string.Empty;

            return (line[index] ?? string.Empty).Trim();
        }

        // ── 诊断导出 ──────────────────────────────────────────────────────────

        /// <summary>
        /// 一条明细都没收到时的诊断：把读到的工作表原样导成 CSV，
        /// 放在 <c>&lt;classify&gt;\tz_debug\</c>（名字 <c>文件名__表名.csv</c>）。
        ///
        /// 为什么要有这个：Excel 部品表的版式各家不同（表头写在第几行、五个列名怎么写、
        /// 是不是拆成上下两行），光看日志判断不出「为什么一条都没收到」。把表原样导出，
        /// 打开 CSV 就能对着改提取规则，不用为了看一眼 Excel 去装读取器。
        /// 导出失败只记日志，不影响流水线。
        /// </summary>
        private static void DumpSheetsForDiagnosis(
            string dumpDirectory,
            string fileName,
            List<KeyValuePair<string, List<string[]>>> sheets,
            DetectorOptions o)
        {
            if (sheets == null || sheets.Count == 0)
                return;

            try
            {
                Directory.CreateDirectory(dumpDirectory);
            }
            catch (IOException ex)
            {
                o.Log("[WARN] 特注品.json：诊断目录建不出来（" + dumpDirectory + "：" + ex.GetType().Name + "）。");
                return;
            }
            catch (UnauthorizedAccessException ex)
            {
                o.Log("[WARN] 特注品.json：诊断目录建不出来（" + dumpDirectory + "：" + ex.GetType().Name + "）。");
                return;
            }

            int dumped = 0;

            foreach (var sheet in sheets)
            {
                if (dumped >= DumpMaxSheets)
                    break;

                if (sheet.Value == null || sheet.Value.Count == 0)
                    continue;

                string path = Path.Combine(
                    dumpDirectory,
                    SafeFileName(Path.GetFileNameWithoutExtension(fileName))
                    + "__" + SafeFileName(sheet.Key) + ".csv");

                try
                {
                    CsvFile.Write(path, null, ClipRows(sheet.Value));
                    dumped++;

                    o.Log("[INFO] 特注品.json：诊断用表已导出 → " + path);
                }
                catch (IOException ex)
                {
                    o.Log("[WARN] 特注品.json：诊断表导出失败（" + path + "：" + ex.GetType().Name + "）。");
                }
                catch (UnauthorizedAccessException ex)
                {
                    o.Log("[WARN] 特注品.json：诊断表导出失败（" + path + "：" + ex.GetType().Name + "）。");
                }
            }
        }

        /// <summary>
        /// 诊断导出前截断：最多 <see cref="DumpMaxRows"/> 行 × <see cref="DumpMaxColumns"/> 列，
        /// 一格最多 <see cref="DumpMaxCellLength"/> 个字符（诊断只看表头怎么写，不需要全文）。
        /// </summary>
        private static List<string[]> ClipRows(List<string[]> rows)
        {
            var clipped = new List<string[]>();

            if (rows == null)
                return clipped;

            int lineCount = Math.Min(rows.Count, DumpMaxRows);

            for (int r = 0; r < lineCount; r++)
            {
                string[] line = rows[r];

                if (line == null)
                {
                    clipped.Add(new string[0]);
                    continue;
                }

                int count = Math.Min(line.Length, DumpMaxColumns);
                var cells = new string[count];

                for (int c = 0; c < count; c++)
                {
                    string cell = line[c] ?? string.Empty;

                    cells[c] = cell.Length > DumpMaxCellLength
                               ? cell.Substring(0, DumpMaxCellLength)
                               : cell;
                }

                clipped.Add(cells);
            }

            return clipped;
        }

        /// <summary>文件名里不能用的字符换成下划线，过长截断（表名可能带 <c>/</c> <c>:</c> <c>*</c> 之类）。</summary>
        private static string SafeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "表";

            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Trim().Length);

            foreach (char ch in name.Trim())
            {
                bool bad = false;

                for (int i = 0; i < invalid.Length; i++)
                {
                    if (invalid[i] == ch)
                    {
                        bad = true;
                        break;
                    }
                }

                sb.Append(bad ? '_' : ch);
            }

            string safe = sb.ToString().Trim();

            if (safe.Length == 0)
                return "表";

            return safe.Length > 60 ? safe.Substring(0, 60) : safe;
        }

        // ── 写 特注品.json ────────────────────────────────────────────────────

        /// <summary>
        /// 写出 特注品.json：UTF-8 不带 BOM（与 <c>parts_info.json</c> 一致），CRLF 缩进两格，
        /// 一条明细一个对象，列名直接当字段名（下游按列名取数；<c>員数</c> 原表没有这一列时为空串）。
        /// </summary>
        private static void WriteJson(string path, string sourceFolder, int fileCount, List<TzEntry> items)
        {
            var sb = new StringBuilder();

            sb.AppendLine("{");
            sb.AppendLine("  \"generated\": \"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "\",");
            sb.AppendLine("  \"source_folder\": \"" + EscapeJson(sourceFolder) + "\",");
            sb.AppendLine("  \"file_count\": " + fileCount.ToString(CultureInfo.InvariantCulture) + ",");
            sb.AppendLine("  \"item_count\": " + items.Count.ToString(CultureInfo.InvariantCulture) + ",");
            sb.AppendLine("  \"columns\": [");

            for (int i = 0; i < OutputColumnNames.Length; i++)
            {
                sb.AppendLine("    \"" + EscapeJson(OutputColumnNames[i]) + "\""
                              + (i < OutputColumnNames.Length - 1 ? "," : string.Empty));
            }

            sb.AppendLine("  ],");
            sb.AppendLine("  \"items\": [");

            for (int i = 0; i < items.Count; i++)
            {
                TzEntry e = items[i];

                sb.AppendLine("    {");
                sb.AppendLine("      \"file\": \"" + EscapeJson(e.File) + "\",");
                sb.AppendLine("      \"drawing\": \"" + EscapeJson(e.DrawingNumber) + "\",");
                sb.AppendLine("      \"sheet\": \"" + EscapeJson(e.Sheet) + "\",");
                sb.AppendLine("      \"row\": " + e.Row.ToString(CultureInfo.InvariantCulture) + ",");
                sb.AppendLine("      \"source\": \""
                              + EscapeJson(string.IsNullOrEmpty(e.Source) ? SourceRule : e.Source)
                              + "\",");
                sb.AppendLine("      \"" + EscapeJson(VarietyKeyword) + "\": \"" + EscapeJson(e.Variety) + "\",");
                sb.AppendLine("      \"" + EscapeJson(PartNameKeyword) + "\": \"" + EscapeJson(e.PartName) + "\",");
                sb.AppendLine("      \"" + EscapeJson(FrameKeyword) + "\": \"" + EscapeJson(e.FrameKind) + "\",");
                sb.AppendLine("      \"" + EscapeJson(PartCodeKeyword) + "\": \"" + EscapeJson(e.PartCode) + "\",");
                sb.AppendLine("      \"" + EscapeJson(QuantityKeyword) + "\": \"" + EscapeJson(e.Quantity) + "\",");
                sb.AppendLine("      \"" + EscapeJson(SpecialSizeKeyword) + "\": \"" + EscapeJson(e.SpecialSize) + "\",");
                sb.AppendLine("      \"" + EscapeJson(DevelopmentNumberKeyword) + "\": \""
                              + EscapeJson(e.DevelopmentNumber) + "\"");
                sb.AppendLine("    }" + (i < items.Count - 1 ? "," : string.Empty));
            }

            sb.AppendLine("  ]");
            sb.AppendLine("}");

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        /// <summary>
        /// JSON 字符串转义：换行先按项目统一规则压成 <c>~</c>（<see cref="CsvFile.SingleLine"/>，
        /// 与 CSV 清单同一套写法，下游不必处理 JSON 里的换行），再转义引号 / 反斜杠 / 控制字符。
        /// 中文日文原样写进 UTF-8，不做 \u 转义（文件本身是 UTF-8，人眼看也方便）。
        /// </summary>
        private static string EscapeJson(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            string text = CsvFile.SingleLine(value);
            var sb = new StringBuilder(text.Length + 8);

            foreach (char ch in text)
            {
                switch (ch)
                {
                    case '"':
                        sb.Append("\\\"");
                        break;

                    case '\\':
                        sb.Append("\\\\");
                        break;

                    case '\t':
                        sb.Append("\\t");
                        break;

                    case '\b':
                        sb.Append("\\b");
                        break;

                    case '\f':
                        sb.Append("\\f");
                        break;

                    default:
                        if (ch < ' ')
                            sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(ch);

                        break;
                }
            }

            return sb.ToString();
        }
    }
}
