using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CadPartSplitter
{
    /// <summary>
    /// 批量处理里单个图纸的结果（成功 / 失败、零件数、输出目录、耗时）。
    /// </summary>
    public sealed class BatchItemResult
    {
        /// <summary>输入 PDF 的完整路径。</summary>
        public string InputFile { get; set; }

        /// <summary>这张图纸结果的输出目录（<c>&lt;输出根目录&gt;\&lt;图纸名&gt;</c>）。</summary>
        public string OutputDirectory { get; set; }

        /// <summary>是否处理成功（单张失败不影响后面的图纸）。</summary>
        public bool Success { get; set; }

        /// <summary>分割出的零件数量；失败时为 0。</summary>
        public int PartCount { get; set; }

        /// <summary>失败原因（<c>异常类型：消息</c>）；成功时为 null。</summary>
        public string ErrorMessage { get; set; }

        /// <summary>这张图纸的处理耗时（毫秒）。</summary>
        public long ElapsedMilliseconds { get; set; }

        /// <summary>
        /// 这张图纸的分阶段耗时摘要（<see cref="PerfTrace.Summary"/>，例如
        /// <c>渲染 6.20s · 检测 3.10s · 导出 0.42s</c>）；关闭性能统计或失败时为 null。
        /// 批量结束后汇总进 <c>classify\perf_batch.csv</c>，用于判断「该优化哪一段」。
        /// </summary>
        public string PerfSummary { get; set; }
    }

    /// <summary>
    /// 批量处理：把一个文件夹里的 PDF 逐张交给 <see cref="PartSplitterService.Run(string, DetectorOptions)"/>，
    /// 一套识别参数走完整个文件夹。
    ///
    /// 约定：
    ///   · 只处理 <c>*.pdf</c>（扩展名比较不分大小写）；默认只看当前文件夹，
    ///     <c>recursive = true</c> 时才连子文件夹一起扫（命令行 <c>--recursive</c>）；
    ///   · 每张图纸仍各自落到独立子文件夹：<c>&lt;输出根目录&gt;\&lt;图纸名&gt;</c>，
    ///     输出根目录留空时取 <c>&lt;输入文件夹&gt;\AiAppData</c> —— 与单文件的
    ///     <c>&lt;图纸目录&gt;\AiAppData\&lt;图纸名&gt;</c> 完全同构，下游 AI 环节不用区分单张 / 批量；
    ///   · <b>批量固定逐张串行（单线程）</b>：并行度取自 <see cref="DetectorOptions.EffectiveJobs"/>，
    ///     而硬上限 <see cref="DetectorOptions.MaxParallelJobs"/> = 1，所以恒为 1 张（<c>--jobs N</c> 也不生效）。
    ///     之所以关掉批量并行：300 DPI 图纸单张在位图阶段峰值约 1.5 GB、PDFium 渲染没有全局锁，
    ///     12 张并行时 20 张里有 16 张在「渲染」阶段失败（<c>classify\perf_batch.csv</c>）。
    ///     并行代码（<c>jobs &gt; 1</c> 走 <see cref="Parallel"/>.For）保留着，调大常量即可恢复；
    ///     页内并行（<see cref="DetectorOptions.IntraPageParallelism"/>）照旧默认开，串行时不会被自动关掉；
    ///   · 并行时每张图纸用一份独立的 <see cref="DetectorOptions.Clone"/>（各自的
    ///     <see cref="DetectorOptions.OutputDirectory"/> / <see cref="DetectorOptions.LastPerf"/>），
    ///     日志回调共用（行首加 <c>[図番号]</c> 前缀，交错的日志仍能一眼分辨属于哪张图）；
    ///     返回结果按输入顺序排列，与完成先后无关 —— 下游取数不受并行影响；
    ///   · 单张失败只记 <c>[ERROR]</c> 并继续下一张，最后汇总成功 / 失败 / 零件总数，
    ///     并把每张的分阶段耗时汇总进 <c>classify\perf_batch.csv</c>；
    ///   · 开始分割之前先做「流水线第一步」：图纸文件夹里的 Excel 部品表 →
    ///     <c>&lt;输出根目录&gt;\classify\特注品.json</c>（<see cref="DetectorOptions.BuildTzJson"/> 打开时）。
    ///     它只读 Excel、与分割结果无关，所以放在最前面：下游一开始就能拿到，且不受某张图纸失败影响；
    ///   · 页码（<see cref="DetectorOptions.PdfPageIndex"/>）对每张图同样生效；
    ///     某张 PDF 页数不够时记为失败并写明原因（不静默换页）。
    /// </summary>
    public static class BatchRunner
    {
        /// <summary>批量模式下要处理的扩展名（比较不分大小写）。</summary>
        public const string PdfExtension = ".pdf";

        /// <summary>
        /// 列出文件夹下的 PDF（仅当前层，按完整路径排序）。
        /// 目录不存在或无权访问时返回空列表，不抛异常。
        /// </summary>
        public static List<string> FindPdfFiles(string directory)
        {
            return FindPdfFiles(directory, false);
        }

        /// <summary>
        /// 列出文件夹下的 PDF（<paramref name="recursive"/> = true 时含子文件夹），按完整路径排序。
        /// 排序是为了让处理顺序稳定（日志与结果可复现）。
        /// </summary>
        public static List<string> FindPdfFiles(string directory, bool recursive)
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
                // 不用 "*.pdf" 通配：Windows 上它会把 *.pdfx、*.pdf_ 之类的长扩展名也一起匹配进来
                if (string.Equals(Path.GetExtension(file), PdfExtension, StringComparison.OrdinalIgnoreCase))
                    files.Add(file);
            }

            files.Sort(StringComparer.OrdinalIgnoreCase);
            return files;
        }

        /// <summary>
        /// 批量处理一个文件夹（仅当前层 PDF）。参数见
        /// <see cref="Run(string, DetectorOptions, bool, Action{int, int, string})"/>。
        /// </summary>
        public static List<BatchItemResult> Run(string directory, DetectorOptions options)
        {
            return Run(directory, options, false, null);
        }

        /// <summary>
        /// 批量处理一个文件夹，逐张返回结果（顺序与 <see cref="FindPdfFiles"/> 一致）。
        ///
        /// <paramref name="options"/> 的 <see cref="DetectorOptions.OutputDirectory"/> 在批量模式下当作
        /// 「输出根目录」：留空取 <c>&lt;输入文件夹&gt;\AiAppData</c>，每张图纸再拼 <c>\&lt;图纸名&gt;</c>。
        /// 循环中会临时改写该属性，结束时（含异常）还原成调用方传进来的值。
        /// </summary>
        /// <param name="directory">输入文件夹。</param>
        /// <param name="options">识别参数（含日志回调）；为 null 时抛 <see cref="ArgumentNullException"/>。</param>
        /// <param name="recursive">是否连子文件夹一起处理。</param>
        /// <param name="progress">每张处理完的回调：<c>(已完成数, 总数, 刚处理完的文件)</c>，可为 null。</param>
        public static List<BatchItemResult> Run(
            string directory,
            DetectorOptions options,
            bool recursive,
            Action<int, int, string> progress)
        {
            if (options == null)
                throw new ArgumentNullException("options");

            if (string.IsNullOrWhiteSpace(directory))
                throw new ArgumentException("输入文件夹为空。", "directory");

            if (!Directory.Exists(directory))
                throw new DirectoryNotFoundException("输入文件夹不存在：" + directory);

            string inputDir = Path.GetFullPath(directory);
            List<string> files = FindPdfFiles(inputDir, recursive);

            options.Log("[INFO] 批量输入  ：" + inputDir + (recursive ? "（含子文件夹）" : "（仅当前文件夹）"));
            options.Log("[INFO] 找到 PDF  ：" + files.Count + " 个");

            if (files.Count == 0)
            {
                options.Log("[WARN] 该文件夹下没有 PDF，未做任何处理。");
                return new List<BatchItemResult>();
            }

            // 输出根目录：留空 → <输入文件夹>\AiAppData（每张图纸再各自一个子文件夹）
            string outputRoot = string.IsNullOrWhiteSpace(options.OutputDirectory)
                                    ? DetectorOptions.GetDefaultBatchOutputDirectory(inputDir)
                                    : options.OutputDirectory;

            options.Log("[INFO] 输出根目录：" + Path.GetFullPath(outputRoot));

            // 流水线第一步：图纸文件夹里的 Excel 部品表 → <输出根目录>\classify\特注品.json
            // （整批共用一份，与 classify\PdfInfoList.txt 同目录；读「カメラ」sheet 的
            //  品種 / 部品名 / 枠区分 / 部品コード / 追加対応特注寸法 五列）。
            // 放在分割之前：Excel 与 PDF 的分割结果无关，先扫一遍能让下游（第 4 步 / AI 补足）
            // 一开始就有 特注品.json，也不受某张图纸分割失败的影响；
            // 同一批图纸的 Excel 只读一遍，不会每张图纸重写一次。
            if (options.BuildTzJson)
            {
                try
                {
                    TzJsonBuilder.Build(
                        inputDir,
                        PdfInfoListBuilder.GetClassifyDirectory(outputRoot, null),
                        recursive,
                        options);
                }
                catch (Exception ex)
                {
                    // 这一步只是附加产物：读 Excel 出问题只记一行警告，不打断后面的分割
                    options.Log("[WARN] 特注品.json：" + ex.GetType().Name + "：" + ex.Message);
                }
            }

            // 并行度：当前 MaxParallelJobs = 1 → EffectiveJobs() 恒返回 1，批量逐张串行（单线程）。
            // 公式（min(CPU 核数, 可用内存 / 单张峰值 1.5 GB, MaxParallelJobs)）与下面的
            // Parallel.For 分支都保留着：把 MaxParallelJobs 调大就恢复多张并行。
            // 串行时 jobs == 1 → 页内并行（IntraPageParallelism）不会被自动关掉，照旧默认开。
            int jobs = options.EffectiveJobs();

            options.Log(jobs > 1
                ? "[INFO] 并行处理  ：" + jobs + " 张图纸同时处理（CPU " + Environment.ProcessorCount
                  + " 核；上限 " + DetectorOptions.MaxParallelJobs + " 张）"
                : "[INFO] 并行处理  ：逐张串行（批量固定单线程，MaxParallelJobs = "
                  + DetectorOptions.MaxParallelJobs + "；页内并行照旧）");

            var results = new BatchItemResult[files.Count];
            var totalWatch = Stopwatch.StartNew();
            int finished = 0;

            // 处理一张图纸的完整动作（串行 / 并行共用同一份代码，行为完全一致，只是在线程池上跑）
            Action<int> processOne = index =>
            {
                string file      = files[index];
                string subfolder = DetectorOptions.GetDrawingFolderName(file, options.PdfPageIndex);
                string outputDir = string.IsNullOrEmpty(subfolder)
                                       ? outputRoot
                                       : Path.Combine(outputRoot, subfolder);

                var item = new BatchItemResult
                {
                    InputFile       = file,
                    OutputDirectory = outputDir
                };

                // 每张图纸一份独立的参数副本：并行时各自改写 OutputDirectory、各自记 LastPerf，互不干扰。
                // Logger 与日志锁是共享的（克隆复制的是同一个回调 / 同一把锁），所以日志仍然有序成行。
                DetectorOptions itemOptions = options.Clone();
                itemOptions.OutputDirectory = outputDir;

                // 批量已经吃满 CPU / 内存时，页内再并行只会互相抢资源 → 关掉
                if (jobs > 1)
                    itemOptions.IntraPageParallelism = false;

                // 日志加 [図番号] 前缀：并行时多张图的日志交替出现，靠前缀一眼看出属于哪张图
                string prefix = "[" + Path.GetFileNameWithoutExtension(file) + "] ";
                itemOptions.Logger = line => options.Log(prefix + line);

                options.Log(string.Empty);
                itemOptions.Log("[INFO] [" + (index + 1) + "/" + files.Count + "] " + Path.GetFileName(file));

                var watch = Stopwatch.StartNew();

                try
                {
                    // 页码超出该 PDF 的页数 → 明确失败，不静默换页（不同图纸页数可能不一样）
                    int pages = TryGetPageCount(file);
                    if (pages > 0 && options.PdfPageIndex >= pages)
                    {
                        throw new InvalidOperationException(
                            "页码 " + options.PdfPageIndex + " 超出该 PDF 的页数"
                            + "（共 " + pages + " 页，页码 0 ~ " + (pages - 1) + "）");
                    }

                    // 用副本跑：批量并行时不能改写共享的 options.OutputDirectory（老代码是「改写-还原」，
                    // 多线程下会互相踩；现在每张图纸自带一份 options）
                    List<PartInfo> parts = PartSplitterService.Run(file, itemOptions);

                    watch.Stop();
                    item.Success             = true;
                    item.PartCount           = parts.Count;
                    item.ElapsedMilliseconds = watch.ElapsedMilliseconds;
                    itemOptions.Log("[DONE] " + Path.GetFileName(file) + "：" + parts.Count + " 个零件 → " + outputDir);
                }
                catch (Exception ex)
                {
                    watch.Stop();
                    item.Success             = false;
                    item.ErrorMessage        = ex.GetType().Name + "：" + ex.Message;
                    item.ElapsedMilliseconds = watch.ElapsedMilliseconds;
                    itemOptions.Log("[ERROR] " + Path.GetFileName(file) + "：" + item.ErrorMessage);
                }

                if (itemOptions.LastPerf != null)
                    item.PerfSummary = itemOptions.LastPerf.Summary();

                results[index] = item;

                int done = Interlocked.Increment(ref finished);
                RaiseProgress(progress, done, files.Count, file);
            };

            if (jobs > 1)
            {
                var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = jobs };
                Parallel.For(0, files.Count, parallelOptions, index => processOne(index));
            }
            else
            {
                for (int i = 0; i < files.Count; i++)
                    processOne(i);
            }

            totalWatch.Stop();

            // 结果按输入顺序（FindPdfFiles 的排序）返回，与并行与否无关 —— 下游取数不看完成顺序
            var ordered = new List<BatchItemResult>(results);
            LogSummary(options, ordered, totalWatch.ElapsedMilliseconds);
            WritePerfSheet(options, ordered, outputRoot, jobs, totalWatch.ElapsedMilliseconds);

            return ordered;
        }

        /// <summary>
        /// 把每张图纸的分阶段耗时写成 <c>&lt;输出根目录&gt;\classify\perf_batch.csv</c>（每张一行）。
        ///
        /// 这是「优化前 / 优化后」对比的数据来源：把 <c>AiAppData</c> 整个删掉、同一批图纸重跑一遍，
        /// 两次的 CSV 逐列对比即可（总毫秒、各阶段毫秒、并行度），不用凭感觉说「快了很多」。
        /// 关闭统计（<see cref="DetectorOptions.ProfilePerformance"/> = false）时不写这个文件。
        /// </summary>
        private static void WritePerfSheet(DetectorOptions options, List<BatchItemResult> results,
                                           string outputRoot, int jobs, long totalMs)
        {
            if (options == null || !options.ProfilePerformance || results == null || results.Count == 0)
                return;

            try
            {
                string classifyDirectory = PdfInfoListBuilder.GetClassifyDirectory(outputRoot, null);

                if (string.IsNullOrEmpty(classifyDirectory))
                    return;

                Directory.CreateDirectory(classifyDirectory);

                string[] header = { "図番号", "文件名", "成功", "零件数", "耗时ms", "阶段耗时", "并行度" };
                var rows = new List<string[]>(results.Count + 1);

                foreach (BatchItemResult item in results)
                {
                    if (item == null)
                        continue;

                    rows.Add(new[]
                    {
                        Path.GetFileNameWithoutExtension(item.InputFile) ?? string.Empty,
                        Path.GetFileName(item.InputFile) ?? string.Empty,
                        item.Success ? "1" : "0",
                        item.PartCount.ToString(),
                        item.ElapsedMilliseconds.ToString(),
                        item.PerfSummary ?? string.Empty,
                        jobs.ToString()
                    });
                }

                rows.Add(new[]
                {
                    "（整批合计）",
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    totalMs.ToString(),
                    "墙钟耗时（并行 " + jobs + " 张）",
                    jobs.ToString()
                });

                string path = Path.Combine(classifyDirectory, "perf_batch.csv");
                CsvFile.Write(path, header, rows);

                options.Log("[INFO] 耗时报表  ：" + path
                            + "（每张图纸一行：总耗时 + 各阶段耗时，用于对比优化前后）");
            }
            catch (Exception ex)
            {
                // 报表只是附加产物：写不出来不影响分割结果
                options.Log("[WARN] perf_batch.csv 写出失败：" + ex.GetType().Name + "：" + ex.Message);
            }
        }

        /// <summary>把成功 / 失败 / 零件总数写进日志（命令行与界面共用）。</summary>
        private static void LogSummary(DetectorOptions options, List<BatchItemResult> results, long elapsedMs)
        {
            int ok = 0;
            int failed = 0;
            int partTotal = 0;

            foreach (BatchItemResult item in results)
            {
                if (item.Success)
                {
                    ok++;
                    partTotal += item.PartCount;
                }
                else
                {
                    failed++;
                }
            }

            options.Log(string.Empty);
            options.Log("[批量完成] 共 " + results.Count + " 张：成功 " + ok + "，失败 " + failed
                        + "，零件合计 " + partTotal + " 个，耗时 "
                        + (elapsedMs / 1000.0).ToString("0.0") + " 秒。");
        }

        /// <summary>进度回调；回调抛异常只当作界面刷新失败，不打断批量处理。</summary>
        private static void RaiseProgress(Action<int, int, string> progress, int done, int total, string file)
        {
            if (progress == null)
                return;

            try
            {
                progress(done, total, file);
            }
            catch (Exception)
            {
                // 忽略：进度只影响界面刷新
            }
        }

        /// <summary>
        /// 读 PDF 页数；读不出来（文件被占用 / 不是有效 PDF）时返回 0，
        /// 让后面的渲染阶段去报具体错误，不在这里提前打断。
        /// </summary>
        private static int TryGetPageCount(string pdfPath)
        {
            try
            {
                return PdfRenderer.GetPageCount(pdfPath);
            }
            catch (Exception)
            {
                return 0;
            }
        }
    }
}
