using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace MSIFAITOOLS.Services
{
    /// <summary>
    /// 悬浮 AI 机器人 → 右键「AI 对话面板」时，给 AI 的「当前文件夹」快照：
    /// 文件夹路径、文件清单（文件名 / 大小 / 修改时间）、文本 / PDF / Excel 文件的开头摘录；
    /// 存在 <c>AiAppData</c> 时还包含其中已经解析好的 PDF / Excel 结果。
    /// </summary>
    internal sealed class AiChatFolderContext
    {
        public AiChatFolderContext(string folderPath, IList<string> filePaths, string contentText)
            : this(folderPath, filePaths, contentText, string.Empty, 0)
        {
        }

        public AiChatFolderContext(string folderPath, IList<string> filePaths, string contentText,
            string aiAppDataPath, int aiAppDataFileCount)
        {
            FolderPath = folderPath ?? string.Empty;
            FilePaths = filePaths ?? new List<string>();
            ContentText = contentText ?? string.Empty;
            AiAppDataPath = aiAppDataPath ?? string.Empty;
            AiAppDataFileCount = aiAppDataFileCount;
        }

        /// <summary>当前选择的文件夹路径。</summary>
        public string FolderPath { get; private set; }

        /// <summary>文件夹第一层的所有文件（完整路径，按文件名排序；不递归子文件夹）。</summary>
        public IList<string> FilePaths { get; private set; }

        /// <summary>拼好的文件夹信息和内容摘录文本（直接交给 AI 的系统提示词）。</summary>
        public string ContentText { get; private set; }

        /// <summary>
        /// 本次实际使用的 AiAppData 目录（当前文件夹本身是 AiAppData，或当前文件夹下的 AiAppData）；
        /// 没有时为空字符串。里面的文件是【开始分解】/ CMD 分析已经生成的 PDF / Excel 解析结果。
        /// </summary>
        public string AiAppDataPath { get; private set; }

        /// <summary>AiAppData 下扫描到的文件数量（递归；二进制数据库也计数，但不会展开内容）。</summary>
        public int AiAppDataFileCount { get; private set; }

        /// <summary>是否找到了 AiAppData 目录。</summary>
        public bool HasAiAppData
        {
            get { return AiAppDataPath.Length > 0; }
        }

        /// <summary>
        /// 生成这份快照时文件夹的指纹（文件数 + 最新修改时间，见
        /// <see cref="AiChatFolderContextBuilder.ComputeFingerprint"/>）。
        /// 用来判断「文件夹内容有没有变过」——没变就不用重新读一遍。
        /// </summary>
        public string Fingerprint { get; set; }
    }

    /// <summary>
    /// 生成 <see cref="AiChatFolderContext"/>：读取第一层文件；存在 <c>AiAppData</c> 时再递归读取
    /// 其中已经解析好的 PDF / Excel 结果（plu_table.txt、tables\table_NN.csv、parts_info.json、xy.txt 等），
    /// 并限制文件数量与摘录总长度，避免文件夹很大时把提示词撑爆。
    /// 不修改、不创建任何文件（只读访问）。
    /// </summary>
    internal static class AiChatFolderContextBuilder
    {
        /// <summary>文件清单最多列出的文件数。</summary>
        public const int MaxListedFiles = 300;

        /// <summary>子文件夹（第一层）最多列出的数量。</summary>
        public const int MaxListedDirectories = 50;

        /// <summary>所有文件内容摘录合计的最大字符数。</summary>
        public const int MaxContentChars = 30000;

        /// <summary>检测到 AiAppData 时，第一层文件内容摘录的合计上限（优先把预算留给解析结果）。</summary>
        public const int MaxContentCharsWithAiAppData = 12000;

        /// <summary>单个文件最多摘录的字符数。</summary>
        public const int MaxCharsPerFile = 6000;

        /// <summary>每个 PDF 最多摘录的页数（从第 1 页开始）。</summary>
        public const int MaxPdfPages = 3;

        /// <summary>每个 Excel 最多摘录的行数（第一个工作表，从第 1 行开始）。</summary>
        public const int MaxExcelRows = 40;

        /// <summary>每个 Excel 行最多摘录的列数。</summary>
        public const int MaxExcelColumns = 30;

        /// <summary>
        /// 分解输出根目录名（与 <see cref="PdfSplitService.OutputRootFolderName"/> 相同）。
        /// 当前文件夹下存在它时，里面的文件是已经解析好的 PDF / Excel 结果，聊天优先使用。
        /// </summary>
        public const string AiAppDataFolderName = "AiAppData";

        /// <summary>AiAppData 文件目录最多列出的文件数（递归）。</summary>
        public const int MaxAiAppDataListedFiles = 300;

        /// <summary>AiAppData 最多摘录内容的文件数（按优先级挑选，避免把提示词撑爆）。</summary>
        public const int MaxAiAppDataExcerptFiles = 32;

        /// <summary>AiAppData 内容摘录合计的最大字符数。</summary>
        public const int MaxAiAppDataContentChars = 35000;

        /// <summary>AiAppData 单个文件最多摘录的字符数。</summary>
        public const int MaxAiAppDataCharsPerFile = 8000;

        /// <summary>AiAppData 同一个子文件夹（通常是一个図番）最多摘录的文件数。</summary>
        public const int MaxAiAppDataFilesPerFolder = 16;

        /// <summary>
        /// AiAppData 递归扫描的文件上限（远大于目录列出上限，保证后面的关键文件也能参与排序；
        /// 超过时只处理前这么多，并在目录里提示）。
        /// </summary>
        private const int MaxAiAppDataScannedFiles = 2400;

        /// <summary>按纯文本摘录的文件扩展名（小写，含点）。</summary>
        private static readonly string[] TextExtensions = new string[]
        {
            ".txt", ".csv", ".tsv", ".md", ".json", ".xml", ".ini", ".cfg", ".conf",
            ".log", ".yaml", ".yml", ".html", ".htm", ".sql", ".cs", ".py", ".ps1", ".bat", ".cmd"
        };

        /// <summary>
        /// 列举文件夹第一层的文件（完整路径，按文件名排序）。文件夹不存在或读取失败时返回空列表。
        /// </summary>
        public static List<string> ListFiles(string folderPath)
        {
            List<string> files = new List<string>();

            if (string.IsNullOrWhiteSpace(folderPath))
            {
                return files;
            }

            try
            {
                if (!Directory.Exists(folderPath))
                {
                    return files;
                }

                files.AddRange(Directory.GetFiles(folderPath, "*", SearchOption.TopDirectoryOnly));
            }
            catch (Exception)
            {
                return files;
            }

            files.Sort(delegate(string left, string right)
            {
                return StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(left), Path.GetFileName(right));
            });

            return files;
        }

        /// <summary>列举文件夹第一层的子文件夹（完整路径，按名称排序）。</summary>
        public static List<string> ListDirectories(string folderPath)
        {
            List<string> directories = new List<string>();

            if (string.IsNullOrWhiteSpace(folderPath))
            {
                return directories;
            }

            try
            {
                if (!Directory.Exists(folderPath))
                {
                    return directories;
                }

                directories.AddRange(Directory.GetDirectories(folderPath, "*", SearchOption.TopDirectoryOnly));
            }
            catch (Exception)
            {
                return directories;
            }

            directories.Sort(delegate(string left, string right)
            {
                return StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(left), Path.GetFileName(right));
            });

            return directories;
        }

        /// <summary>
        /// 根据文件夹路径生成上下文快照。文件夹不存在也会返回一个可读的说明文本（不抛异常）。
        /// </summary>
        public static AiChatFolderContext Build(string folderPath)
        {
            return Build(folderPath, null);
        }

        /// <summary>
        /// 算一个「文件夹有没有变过」的指纹：文件数 + 最新修改时间
        /// （第一层文件 + <c>AiAppData</c> 递归的全部文件）。
        /// 不读任何文件内容，只取元数据 —— 很快。
        /// <para>
        /// 算不出来（无权限 / 路径异常）时返回一个每次都不同的值，这样调用方的缓存一定不会命中
        /// （宁可重新读一遍，也不要拿过期的快照回答）。
        /// </para>
        /// </summary>
        public static string ComputeFingerprint(string folderPath)
        {
            string folder = (folderPath ?? string.Empty).Trim();

            if (folder.Length == 0 || !Directory.Exists(folder))
            {
                return "missing:" + Guid.NewGuid().ToString("N");
            }

            try
            {
                int count = 0;
                long maxTicks = 0;

                foreach (string file in Directory.GetFiles(folder))
                {
                    count++;

                    long ticks = File.GetLastWriteTimeUtc(file).Ticks;

                    if (ticks > maxTicks)
                    {
                        maxTicks = ticks;
                    }
                }

                string aiAppData = FindAiAppDataFolder(folder);

                if (aiAppData.Length > 0 && Directory.Exists(aiAppData))
                {
                    foreach (string file in Directory.GetFiles(aiAppData, "*", SearchOption.AllDirectories))
                    {
                        count++;

                        long ticks = File.GetLastWriteTimeUtc(file).Ticks;

                        if (ticks > maxTicks)
                        {
                            maxTicks = ticks;
                        }
                    }
                }

                return count.ToString(CultureInfo.InvariantCulture) + ":" +
                    maxTicks.ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return "error:" + Guid.NewGuid().ToString("N");
            }
        }

        /// <summary>
        /// 根据文件夹路径生成上下文快照，并按用户问题给 AiAppData 里的図番排序。
        /// <para>
        /// 当前文件夹下（或当前文件夹本身就是）<c>AiAppData</c> 时，递归读取【开始分解】/ CMD 分析
        /// 已经生成的 PDF / Excel 解析结果（plu_table.txt、tables\table_NN.csv、parts_info.json、xy.txt、
        /// classify\* 等），优先于第一层 PDF / Excel 的原文摘录。
        /// </para>
        /// </summary>
        /// <param name="folderPath">主画面当前选择的文件夹。</param>
        /// <param name="question">用户问题；用于优先摘录问题里出现的図番（可为 null）。</param>
        public static AiChatFolderContext Build(string folderPath, string question)
        {
            string folder = (folderPath ?? string.Empty).Trim();
            List<string> files = ListFiles(folder);

            if (folder.Length == 0 || !Directory.Exists(folder))
            {
                StringBuilder missing = new StringBuilder();
                missing.AppendLine("【当前文件夹】");
                missing.AppendLine(folder.Length == 0 ? "（未选择文件夹）" : folder);
                missing.AppendLine("该文件夹不存在或无法读取。");

                AiChatFolderContext missingContext =
                    new AiChatFolderContext(folder, files, missing.ToString().TrimEnd());
                missingContext.Fingerprint = ComputeFingerprint(folder);

                return missingContext;
            }

            string aiAppDataPath = FindAiAppDataFolder(folder);
            List<AiAppDataFile> aiAppDataFiles = ListAiAppDataFiles(aiAppDataPath);
            MarkQuestionMatchedFolders(aiAppDataFiles, question);
            bool hasAiAppDataContent = HasAiAppDataContent(aiAppDataFiles);
            bool preferAiAppData = HasAiAppDataParsedOutput(aiAppDataFiles);

            StringBuilder builder = new StringBuilder();
            builder.AppendLine("【当前文件夹】");
            builder.AppendLine(folder);
            builder.AppendLine("文件数量：" + files.Count.ToString(CultureInfo.InvariantCulture) + "（不包含子文件夹）");

            List<string> directories = ListDirectories(folder);

            if (directories.Count > 0)
            {
                builder.AppendLine();
                builder.AppendLine("【子文件夹（第一层）】");
                int listedDirectories = Math.Min(directories.Count, MaxListedDirectories);

                for (int i = 0; i < listedDirectories; i++)
                {
                    builder.AppendLine("- " + Path.GetFileName(directories[i]));
                }

                if (directories.Count > listedDirectories)
                {
                    builder.AppendLine("…（其余 " +
                        (directories.Count - listedDirectories).ToString(CultureInfo.InvariantCulture) +
                        " 个子文件夹未列出）");
                }
            }

            builder.AppendLine();
            builder.AppendLine("【文件清单】");

            if (files.Count == 0)
            {
                builder.AppendLine("（文件夹中没有文件）");
            }
            else
            {
                int listedFiles = Math.Min(files.Count, MaxListedFiles);

                for (int i = 0; i < listedFiles; i++)
                {
                    string file = files[i];
                    builder.Append("- ").Append(Path.GetFileName(file));

                    string metadata = BuildFileMetadata(file);

                    if (metadata.Length > 0)
                    {
                        builder.Append("（").Append(metadata).Append("）");
                    }

                    builder.AppendLine();
                }

                if (files.Count > listedFiles)
                {
                    builder.AppendLine("…（只列出前 " + listedFiles.ToString(CultureInfo.InvariantCulture) +
                        " 个文件，其余 " + (files.Count - listedFiles).ToString(CultureInfo.InvariantCulture) + " 个未列出）");
                }
            }

            if (aiAppDataPath.Length > 0)
            {
                AppendAiAppDataSection(builder, aiAppDataPath, aiAppDataFiles, hasAiAppDataContent);
            }

            builder.AppendLine();
            builder.AppendLine("【第一层文件内容摘录】");
            builder.AppendLine("（只摘录文本 / PDF / Excel 文件的开头部分；超过上限的内容会被省略。）");

            if (preferAiAppData)
            {
                builder.AppendLine("（已检测到 AiAppData：已有对应解析结果的 PDF / Excel 原文不再重复摘录，优先使用上面的解析结果。）");
            }

            int remaining = preferAiAppData ? MaxContentCharsWithAiAppData : MaxContentChars;
            int extractedCount = 0;

            for (int i = 0; i < files.Count && remaining > 0; i++)
            {
                string file = files[i];

                if (ShouldSkipRawFile(file, aiAppDataFiles))
                {
                    continue;
                }

                if (!IsContentSupported(file))
                {
                    continue;
                }

                string excerpt;

                try
                {
                    excerpt = BuildFileExcerpt(file, Math.Min(MaxCharsPerFile, remaining));
                }
                catch (Exception ex)
                {
                    excerpt = "（无法读取该文件：" + Shorten(ex.Message, 120) + "）";
                }

                if (string.IsNullOrEmpty(excerpt))
                {
                    continue;
                }

                if (excerpt.Length > remaining)
                {
                    excerpt = Truncate(excerpt, remaining, "\n（已达到摘录上限，已截断）");
                }

                builder.AppendLine();
                builder.AppendLine("----- 文件：" + Path.GetFileName(file) + " -----");
                builder.AppendLine(excerpt);

                remaining -= excerpt.Length;
                extractedCount++;
            }

            if (extractedCount == 0)
            {
                builder.AppendLine("（没有可摘录的文本 / PDF / Excel 内容）");
            }
            else if (remaining <= 0)
            {
                builder.AppendLine("（已达到文件内容摘录总上限，其余文件只列出文件名）");
            }

            AiChatFolderContext built = new AiChatFolderContext(folder, files, builder.ToString().TrimEnd(),
                aiAppDataPath, aiAppDataFiles.Count);
            built.Fingerprint = ComputeFingerprint(folder);

            return built;
        }

        /// <summary>该文件是否支持内容摘录（文本 / PDF / Excel）。</summary>
        public static bool IsContentSupported(string filePath)
        {
            string extension = Path.GetExtension(filePath);

            if (string.IsNullOrEmpty(extension))
            {
                return false;
            }

            extension = extension.ToLowerInvariant();

            if (extension == ".pdf" || IsExcelExtension(extension))
            {
                return true;
            }

            for (int i = 0; i < TextExtensions.Length; i++)
            {
                if (string.Equals(TextExtensions[i], extension, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsExcelExtension(string extension)
        {
            return extension == ".xlsx" || extension == ".xlsm" || extension == ".xls" || extension == ".xlsb";
        }

        /// <summary>AiAppData 里的一个文件（只用于排序 / 摘录，不修改文件）。</summary>
        private sealed class AiAppDataFile
        {
            public AiAppDataFile(string fullPath, string relativePath, string topFolder, int priority)
            {
                FullPath = fullPath;
                RelativePath = relativePath;
                TopFolder = topFolder;
                Priority = priority;
            }

            /// <summary>完整路径。</summary>
            public string FullPath { get; private set; }

            /// <summary>相对 AiAppData 的路径（用 \ 分隔）。</summary>
            public string RelativePath { get; private set; }

            /// <summary>第一层子文件夹名（AiAppData 根目录下的文件为空字符串）。</summary>
            public string TopFolder { get; private set; }

            /// <summary>越小越先摘录（0 = plu_table.txt，99 = 不摘录）。</summary>
            public int Priority { get; private set; }

            /// <summary>用户问题里是否提到了这个子文件夹（通常是一个図番）。</summary>
            public bool IsQuestionMatched { get; set; }
        }

        /// <summary>
        /// 找当前文件夹下的 AiAppData；当前文件夹本身叫 AiAppData 时直接用它。
        /// 找不到 / 无权限时返回空字符串。
        /// </summary>
        private static string FindAiAppDataFolder(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                return string.Empty;
            }

            try
            {
                string trimmed = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string name = Path.GetFileName(trimmed);

                if (string.Equals(name, AiAppDataFolderName, StringComparison.OrdinalIgnoreCase))
                {
                    return folder;
                }

                string candidate = Path.Combine(folder, AiAppDataFolderName);

                return Directory.Exists(candidate) ? candidate : string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>递归列举 AiAppData 下的文件（只读；按优先级 / 図番排序）。</summary>
        private static List<AiAppDataFile> ListAiAppDataFiles(string root)
        {
            List<AiAppDataFile> files = new List<AiAppDataFile>();

            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            {
                return files;
            }

            try
            {
                CollectAiAppDataFiles(root, root, files);
            }
            catch (Exception)
            {
                // 网络路径 / 权限问题：返回已经读到的部分
            }

            SortAiAppDataFiles(files);

            return files;
        }

        /// <summary>逐层递归（单个子目录读不了时只跳过该目录，不影响其它目录）。</summary>
        private static void CollectAiAppDataFiles(string root, string current, List<AiAppDataFile> files)
        {
            if (files.Count >= MaxAiAppDataScannedFiles)
            {
                return;
            }

            string[] paths = null;

            try
            {
                paths = Directory.GetFiles(current, "*", SearchOption.TopDirectoryOnly);
            }
            catch (Exception)
            {
                // 当前目录读不了：继续尝试子目录
            }

            if (paths != null)
            {
                Array.Sort<string>(paths, StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < paths.Length; i++)
                {
                    string relativePath = GetRelativePath(root, paths[i]);
                    string topFolder = GetAiAppDataTopFolder(relativePath);

                    files.Add(new AiAppDataFile(
                        paths[i], relativePath, topFolder, GetAiAppDataPriority(relativePath)));

                    if (files.Count >= MaxAiAppDataScannedFiles)
                    {
                        return;
                    }
                }
            }

            string[] directories = null;

            try
            {
                directories = Directory.GetDirectories(current, "*", SearchOption.TopDirectoryOnly);
            }
            catch (Exception)
            {
                return;
            }

            if (directories == null)
            {
                return;
            }

            Array.Sort<string>(directories, StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < directories.Length; i++)
            {
                try
                {
                    // 不跟符号链接 / 联接点，避免 AiAppData 里出现循环目录时无限递归
                    FileAttributes attributes = File.GetAttributes(directories[i]);

                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }
                }
                catch (Exception)
                {
                    continue;
                }

                CollectAiAppDataFiles(root, directories[i], files);
            }
        }

        /// <summary>相对路径（AiAppData 根目录为基准，统一用 \ 分隔）。</summary>
        private static string GetRelativePath(string root, string path)
        {
            string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                Path.DirectorySeparatorChar;

            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return path.Substring(prefix.Length);
            }

            return Path.GetFileName(path);
        }

        /// <summary>相对路径的第一层子文件夹名；根目录文件返回空字符串。</summary>
        private static string GetAiAppDataTopFolder(string relativePath)
        {
            string normalized = relativePath.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            int separator = normalized.IndexOf(Path.DirectorySeparatorChar);

            return separator > 0 ? normalized.Substring(0, separator) : string.Empty;
        }

        /// <summary>
        /// AiAppData 文件的摘录优先级：部品表 &gt; 解析 CSV / 分类清单 &gt; 原始表格 &gt; 坐标 &gt; 其它文本。
        /// 99 = 只列文件名，不展开内容（例如 SQLite 数据库）。
        /// </summary>
        private static int GetAiAppDataPriority(string relativePath)
        {
            string fileName = Path.GetFileName(relativePath);
            string extension = Path.GetExtension(relativePath).ToLowerInvariant();
            string normalized = relativePath.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);

            if (string.Equals(fileName, "plu_table.txt", StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            if (string.Equals(fileName, "01_基本図_部品機能情報.csv", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "01_アッセンブリ図_部品機能情報.csv", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "PdfInfoList.txt", StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }

            if (string.Equals(fileName, "02_要領図_部品機能情報.csv", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "01_アッセンブリ図_要領図.csv", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "特注品.csv", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "特注品.json", StringComparison.OrdinalIgnoreCase))
            {
                return 2;
            }

            bool underTables = normalized.StartsWith("tables" + Path.DirectorySeparatorChar,
                                    StringComparison.OrdinalIgnoreCase) ||
                                normalized.IndexOf(Path.DirectorySeparatorChar + "tables" +
                                    Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) >= 0;

            if (underTables && extension == ".csv")
            {
                return 3;
            }

            if (string.Equals(fileName, "parts_info.json", StringComparison.OrdinalIgnoreCase))
            {
                return 4;
            }

            if (string.Equals(fileName, "xy.txt", StringComparison.OrdinalIgnoreCase))
            {
                return 5;
            }

            if (string.Equals(fileName, "table.txt", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "plu_text.txt", StringComparison.OrdinalIgnoreCase))
            {
                return 6;
            }

            if (string.Equals(fileName, "plu_layout.txt", StringComparison.OrdinalIgnoreCase))
            {
                return 7;
            }

            if (string.Equals(fileName, "plu_image.txt", StringComparison.OrdinalIgnoreCase))
            {
                return 8;
            }

            if (string.Equals(fileName, "plu_all.txt", StringComparison.OrdinalIgnoreCase))
            {
                return 9;
            }

            if (extension == ".csv" || extension == ".tsv")
            {
                return 6;
            }

            if (extension == ".json")
            {
                return 7;
            }

            if (extension == ".txt" || extension == ".md")
            {
                return 8;
            }

            if (extension == ".pdf")
            {
                return 9;
            }

            if (IsExcelExtension(extension))
            {
                return 10;
            }

            return 99;
        }

        /// <summary>把 AiAppData 的目录和内容摘录追加到上下文。</summary>
        private static void AppendAiAppDataSection(StringBuilder builder, string root,
            List<AiAppDataFile> files, bool hasContent)
        {
            builder.AppendLine();
            builder.AppendLine("【AiAppData：PDF / Excel 已解析结果】");
            builder.AppendLine("路径：" + root);
            builder.AppendLine("说明：这是【开始分解】/ CMD 分析已经生成的解析结果。回答图纸、部品表、坐标、分类等问题时，优先使用这里的内容；不要让用户重新分解。");
            builder.AppendLine("文件数量：" + files.Count.ToString(CultureInfo.InvariantCulture) +
                "（递归；SQLite 数据库等二进制文件只列清单，不展开内容）");

            if (files.Count == 0)
            {
                builder.AppendLine("（AiAppData 文件夹是空的）");
                return;
            }

            List<string> subfolders = ListDirectories(root);

            if (subfolders.Count > 0)
            {
                builder.AppendLine();
                builder.AppendLine("【AiAppData 子文件夹（第一层）】");
                int listedSubfolders = Math.Min(subfolders.Count, MaxListedDirectories);

                for (int i = 0; i < listedSubfolders; i++)
                {
                    builder.AppendLine("- " + Path.GetFileName(subfolders[i]));
                }

                if (subfolders.Count > listedSubfolders)
                {
                    builder.AppendLine("…（其余 " +
                        (subfolders.Count - listedSubfolders).ToString(CultureInfo.InvariantCulture) +
                        " 个子文件夹未列出）");
                }
            }

            builder.AppendLine();
            builder.AppendLine("【AiAppData 文件目录（按优先级排序，最多 " +
                MaxAiAppDataListedFiles.ToString(CultureInfo.InvariantCulture) + " 个）】");
            AppendAiAppDataDirectory(builder, files);

            builder.AppendLine();
            builder.AppendLine("【AiAppData 内容摘录】");
            builder.AppendLine("（优先摘录 plu_table.txt / 01_*.csv / tables\\table_NN.csv / parts_info.json / xy.txt 等；问题里出现的図番优先；单文件与合计有上限。）");

            if (!hasContent)
            {
                builder.AppendLine("（没有可直接摘录的文本 / PDF / Excel；MSIF_Parts.db 等数据库请在【部品信息】画面查看。）");
                return;
            }

            AppendAiAppDataExcerpts(builder, files);
        }

        /// <summary>列出 AiAppData 文件（相对路径 + 大小 / 修改时间）。</summary>
        private static void AppendAiAppDataDirectory(StringBuilder builder, List<AiAppDataFile> files)
        {
            int listedFiles = Math.Min(files.Count, MaxAiAppDataListedFiles);

            for (int i = 0; i < listedFiles; i++)
            {
                AiAppDataFile file = files[i];
                builder.Append("- ").Append(file.RelativePath);

                // 只为关键文件（部品表 / CSV / 坐标等）附大小和时间，避免目录本身占用太多提示词
                string metadata = file.Priority <= 5 ? BuildFileMetadata(file.FullPath) : string.Empty;

                if (metadata.Length > 0)
                {
                    builder.Append("（").Append(metadata).Append("）");
                }

                builder.AppendLine();
            }

            if (files.Count > listedFiles)
            {
                builder.AppendLine("…（只列出前 " + listedFiles.ToString(CultureInfo.InvariantCulture) +
                    " 个文件，其余 " + (files.Count - listedFiles).ToString(CultureInfo.InvariantCulture) +
                    " 个未列出）");
            }

            if (files.Count >= MaxAiAppDataScannedFiles)
            {
                builder.AppendLine("…（递归扫描达到上限 " + MaxAiAppDataScannedFiles.ToString(CultureInfo.InvariantCulture) +
                    " 个文件，可能还有文件未列出）");
            }
        }

        /// <summary>
        /// 按优先级摘录 AiAppData 的内容：问题里提到的図番优先，然后部品表 / 解析 CSV / 坐标；
        /// 同一个子文件夹最多摘录 <see cref="MaxAiAppDataFilesPerFolder"/> 个文件，避免一张图占满预算。
        /// </summary>
        private static void AppendAiAppDataExcerpts(StringBuilder builder, List<AiAppDataFile> files)
        {
            int remaining = MaxAiAppDataContentChars;
            int extractedCount = 0;
            Dictionary<string, int> perFolderCounts =
                new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < files.Count && remaining > 0 &&
                extractedCount < MaxAiAppDataExcerptFiles; i++)
            {
                AiAppDataFile file = files[i];

                if (!IsContentSupported(file.FullPath))
                {
                    continue;
                }

                string folderKey = file.TopFolder.Length == 0 ? "." : file.TopFolder;
                int folderCount;

                perFolderCounts.TryGetValue(folderKey, out folderCount);

                if (folderCount >= MaxAiAppDataFilesPerFolder)
                {
                    continue;
                }

                int fairShare = remaining / Math.Max(1, files.Count - i);
                int maxChars = Math.Min(GetAiAppDataMaxChars(file.Priority), Math.Max(1000, fairShare));

                if (maxChars > remaining)
                {
                    maxChars = remaining;
                }

                if (maxChars <= 0)
                {
                    break;
                }

                string excerpt;

                try
                {
                    excerpt = BuildFileExcerpt(file.FullPath, maxChars);
                }
                catch (Exception ex)
                {
                    excerpt = "（无法读取该文件：" + Shorten(ex.Message, 120) + "）";
                }

                if (string.IsNullOrEmpty(excerpt))
                {
                    continue;
                }

                if (excerpt.Length > remaining)
                {
                    excerpt = Truncate(excerpt, remaining, "\n（已达到摘录上限，已截断）");
                }

                builder.AppendLine();
                builder.AppendLine("----- AiAppData\\" + file.RelativePath + " -----");
                builder.AppendLine(excerpt);

                remaining -= excerpt.Length;
                extractedCount++;
                perFolderCounts[folderKey] = folderCount + 1;
            }

            if (extractedCount == 0)
            {
                builder.AppendLine("（没有可摘录的 AiAppData 内容）");
            }
            else if (extractedCount >= MaxAiAppDataExcerptFiles)
            {
                builder.AppendLine("（已达到 AiAppData 摘录文件数上限，其余文件只列在目录里；可在问题里写出図番或文件名再问一次）");
            }
            else if (remaining <= 0)
            {
                builder.AppendLine("（已达到 AiAppData 内容摘录总上限，其余文件只列在目录里；可在问题里写出図番或文件名再问一次）");
            }
        }

        /// <summary>单个 AiAppData 文件最多摘录多少字符（实际还会受剩余总预算限制）。</summary>
        private static int GetAiAppDataMaxChars(int priority)
        {
            if (priority <= 0)
            {
                return MaxAiAppDataCharsPerFile;
            }

            if (priority == 1)
            {
                return 7000;
            }

            if (priority == 2)
            {
                return 6000;
            }

            if (priority == 3)
            {
                return 5000;
            }

            if (priority == 4)
            {
                return 4000;
            }

            if (priority == 5)
            {
                return 3000;
            }

            return 2500;
        }

        /// <summary>问题里出现某个子文件夹名（図番）时，该文件夹的文件排到最前。</summary>
        private static void MarkQuestionMatchedFolders(List<AiAppDataFile> files, string question)
        {
            if (files == null || files.Count == 0)
            {
                return;
            }

            string text = question ?? string.Empty;

            for (int i = 0; i < files.Count; i++)
            {
                string topFolder = files[i].TopFolder;

                if (text.Length == 0 || topFolder.Length < 3)
                {
                    continue;
                }

                // 页目录 <図番>_P<页码> 与 <図番> 视为同一张图：问题里写図番时页目录也优先
                string matchName = topFolder;
                int pageSuffix = topFolder.IndexOf("_P", StringComparison.OrdinalIgnoreCase);

                if (pageSuffix > 0)
                {
                    matchName = topFolder.Substring(0, pageSuffix);
                }

                if (matchName.Length >= 3 &&
                    text.IndexOf(matchName, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    files[i].IsQuestionMatched = true;
                }
            }

            SortAiAppDataFiles(files);
        }

        /// <summary>排序：问题里提到的図番 → 优先级 → 子文件夹名 → 相对路径。</summary>
        private static void SortAiAppDataFiles(List<AiAppDataFile> files)
        {
            files.Sort(delegate(AiAppDataFile left, AiAppDataFile right)
            {
                int compare = (left.IsQuestionMatched ? 0 : 1).CompareTo(right.IsQuestionMatched ? 0 : 1);

                if (compare != 0)
                {
                    return compare;
                }

                compare = left.Priority.CompareTo(right.Priority);

                if (compare != 0)
                {
                    return compare;
                }

                compare = StringComparer.OrdinalIgnoreCase.Compare(left.TopFolder, right.TopFolder);

                if (compare != 0)
                {
                    return compare;
                }

                return StringComparer.OrdinalIgnoreCase.Compare(left.RelativePath, right.RelativePath);
            });
        }

        /// <summary>AiAppData 里是否有可直接摘录的内容（不是只有 MSIF_Parts.db 这类二进制）。</summary>
        private static bool HasAiAppDataContent(List<AiAppDataFile> files)
        {
            if (files == null)
            {
                return false;
            }

            for (int i = 0; i < files.Count; i++)
            {
                if (IsContentSupported(files[i].FullPath))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// AiAppData 里是否有「解析 PDF / Excel 得到的关键结果」（plu_table / CSV / tables / parts_info / xy）。
        /// 只有 output 里的导出 Excel 不算 —— 这时第一层 PDF 的原文摘录仍保留完整预算。
        /// </summary>
        private static bool HasAiAppDataParsedOutput(List<AiAppDataFile> files)
        {
            if (files == null)
            {
                return false;
            }

            for (int i = 0; i < files.Count; i++)
            {
                string topFolder = files[i].TopFolder;

                // classify（分类清单）/ output（导出 Excel）不算「某张图的解析结果」，
                // 避免只有分类清单时把第一层 PDF 的摘录预算压到 12000 字。
                if (string.Equals(topFolder, "classify", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(topFolder, "output", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string fileName = Path.GetFileName(files[i].RelativePath);

                // 特注品 是 Excel 的解析结果，不代表 PDF 已有解析结果
                if (string.Equals(fileName, "特注品.csv", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(fileName, "特注品.json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (IsContentSupported(files[i].FullPath) &&
                    GetAiAppDataPriority(files[i].RelativePath) <= 5)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 第一层原始文件是否已经有对应的 AiAppData 解析结果：
        /// PDF 看 plu_table.txt / xy.txt / table.txt / parts_info.json / tables\*.csv；
        /// Excel 看特注品.csv / 特注品.json。有就跳过原文摘录（清单仍然列出）。
        /// </summary>
        private static bool ShouldSkipRawFile(string filePath, List<AiAppDataFile> aiAppDataFiles)
        {
            if (aiAppDataFiles == null || aiAppDataFiles.Count == 0)
            {
                return false;
            }

            string extension = Path.GetExtension(filePath).ToLowerInvariant();
            string drawingName = Path.GetFileNameWithoutExtension(filePath);

            if (extension == ".pdf")
            {
                for (int i = 0; i < aiAppDataFiles.Count; i++)
                {
                    AiAppDataFile aiFile = aiAppDataFiles[i];

                    if (!IsSameDrawingFolder(aiFile.TopFolder, drawingName))
                    {
                        continue;
                    }

                    string relativePath = aiFile.RelativePath;
                    string fileName = Path.GetFileName(relativePath);

                    if (string.Equals(fileName, "plu_table.txt", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(fileName, "xy.txt", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(fileName, "table.txt", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(fileName, "parts_info.json", StringComparison.OrdinalIgnoreCase) ||
                        GetAiAppDataPriority(relativePath) == 1 ||
                        GetAiAppDataPriority(relativePath) == 3)
                    {
                        return true;
                    }
                }

                return false;
            }

            if (IsExcelExtension(extension))
            {
                for (int i = 0; i < aiAppDataFiles.Count; i++)
                {
                    AiAppDataFile aiFile = aiAppDataFiles[i];

                    if (!IsSameDrawingFolder(aiFile.TopFolder, drawingName))
                    {
                        continue;
                    }

                    string fileName = Path.GetFileName(aiFile.RelativePath);

                    if (string.Equals(fileName, "特注品.csv", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(fileName, "特注品.json", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// AiAppData 的第一层子文件夹是否对应这张图（PDF / Excel 文件名去扩展名）；
        /// 页目录 <c>&lt;図番&gt;_P&lt;页码&gt;</c> 也算同一个図番。
        /// </summary>
        private static bool IsSameDrawingFolder(string topFolder, string drawingName)
        {
            if (string.IsNullOrEmpty(topFolder) || string.IsNullOrEmpty(drawingName))
            {
                return false;
            }

            if (string.Equals(topFolder, drawingName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return topFolder.StartsWith(drawingName + "_P", StringComparison.OrdinalIgnoreCase);
        }

        private static string BuildFileExcerpt(string filePath, int maxChars)
        {
            string extension = Path.GetExtension(filePath).ToLowerInvariant();

            if (extension == ".pdf")
            {
                return ReadPdfExcerpt(filePath, maxChars);
            }

            if (IsExcelExtension(extension))
            {
                return ReadExcelExcerpt(filePath, maxChars);
            }

            return ReadTextExcerpt(filePath, maxChars);
        }

        private static string BuildFileMetadata(string filePath)
        {
            StringBuilder builder = new StringBuilder();

            try
            {
                FileInfo info = new FileInfo(filePath);

                if (info.Exists)
                {
                    builder.Append(FormatSize(info.Length));
                    builder.Append("，");
                    builder.Append(info.LastWriteTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
                }
            }
            catch (Exception)
            {
                // 文件刚被删除 / 无权访问：只显示文件名
            }

            return builder.ToString();
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024L)
            {
                return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            }

            double kb = bytes / 1024.0;

            if (kb < 1024.0)
            {
                return kb.ToString("0.#", CultureInfo.InvariantCulture) + " KB";
            }

            double mb = kb / 1024.0;

            if (mb < 1024.0)
            {
                return mb.ToString("0.#", CultureInfo.InvariantCulture) + " MB";
            }

            return (mb / 1024.0).ToString("0.##", CultureInfo.InvariantCulture) + " GB";
        }

        private static string ReadTextExcerpt(string filePath, int maxChars)
        {
            // 和 MemberPartCatalog 读文本的策略一致：严格 UTF-8 失败时按 Shift-JIS，再退回系统默认编码
            try
            {
                return NormalizeExcerpt(ReadWithEncoding(filePath, new UTF8Encoding(false, true), maxChars));
            }
            catch (DecoderFallbackException)
            {
                // 不是 UTF-8 → 换 Shift-JIS 再试
            }

            try
            {
                return NormalizeExcerpt(ReadWithEncoding(filePath, Encoding.GetEncoding(932), maxChars));
            }
            catch (ArgumentException)
            {
                // 没有 Shift-JIS 代码页 → 用系统默认编码
            }
            catch (NotSupportedException)
            {
                // 同上
            }

            return NormalizeExcerpt(ReadWithEncoding(filePath, Encoding.Default, maxChars));
        }

        private static string ReadWithEncoding(string filePath, Encoding encoding, int maxChars)
        {
            if (maxChars <= 0)
            {
                return string.Empty;
            }

            using (StreamReader reader = new StreamReader(filePath, encoding, true))
            {
                char[] buffer = new char[maxChars];
                int read = 0;

                while (read < buffer.Length)
                {
                    int count = reader.Read(buffer, read, buffer.Length - read);

                    if (count <= 0)
                    {
                        break;
                    }

                    read += count;
                }

                string text = new string(buffer, 0, read);

                if (read == buffer.Length && reader.Peek() >= 0)
                {
                    text += "\n（内容过长，已截断）";
                }

                return text;
            }
        }

        private static string NormalizeExcerpt(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            return text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        }

        private static string ReadPdfExcerpt(string filePath, int maxChars)
        {
            StringBuilder builder = new StringBuilder();

            using (PdfDocument document = PdfDocument.Open(filePath))
            {
                int pageCount = Math.Min(document.NumberOfPages, MaxPdfPages);

                for (int pageNumber = 1; pageNumber <= pageCount; pageNumber++)
                {
                    Page page = document.GetPage(pageNumber);
                    string pageText = page.Text ?? string.Empty;
                    pageText = pageText.Trim();

                    if (pageText.Length == 0)
                    {
                        continue;
                    }

                    builder.Append("--- 第 ")
                        .Append(pageNumber.ToString(CultureInfo.InvariantCulture))
                        .AppendLine(" 页 ---");
                    builder.AppendLine(pageText);

                    if (builder.Length >= maxChars)
                    {
                        break;
                    }
                }

                if (document.NumberOfPages > pageCount)
                {
                    builder.Append("（PDF 共 ")
                        .Append(document.NumberOfPages.ToString(CultureInfo.InvariantCulture))
                        .Append(" 页，这里只摘录前 ")
                        .Append(pageCount.ToString(CultureInfo.InvariantCulture))
                        .AppendLine(" 页）");
                }
            }

            string result = NormalizeExcerpt(builder.ToString());

            if (result.Length == 0)
            {
                return "（未提取到文字，可能是扫描图片或只含图形）";
            }

            return Truncate(result, maxChars, "\n（内容过长，已截断）");
        }

        private static string ReadExcelExcerpt(string filePath, int maxChars)
        {
            List<string> notes = new List<string>();
            List<string[]> rows = XlsxSheetReader.ReadFirstSheet(filePath, notes);
            StringBuilder builder = new StringBuilder();
            int rowCount = Math.Min(rows.Count, MaxExcelRows);

            for (int rowIndex = 0; rowIndex < rowCount; rowIndex++)
            {
                string[] row = rows[rowIndex];

                if (row == null)
                {
                    continue;
                }

                string line = JoinRow(row);

                if (line.Trim().Length == 0)
                {
                    continue;
                }

                builder.AppendLine(line);

                if (builder.Length >= maxChars)
                {
                    break;
                }
            }

            if (rows.Count > rowCount)
            {
                builder.Append("（工作表共 ")
                    .Append(rows.Count.ToString(CultureInfo.InvariantCulture))
                    .Append(" 行，这里只摘录前 ")
                    .Append(rowCount.ToString(CultureInfo.InvariantCulture))
                    .AppendLine(" 行）");
            }

            string result = builder.ToString().Trim();

            if (result.Length == 0)
            {
                return "（工作表为空或未读取到内容）";
            }

            if (result.Length > maxChars)
            {
                result = Truncate(result, maxChars, "\n（内容过长，已截断）");
            }

            return result;
        }

        private static string JoinRow(string[] row)
        {
            StringBuilder builder = new StringBuilder();
            int columnCount = Math.Min(row.Length, MaxExcelColumns);

            for (int i = 0; i < columnCount; i++)
            {
                if (i > 0)
                {
                    builder.Append('\t');
                }

                string cell = row[i] ?? string.Empty;
                builder.Append(cell.Replace("\r", " ").Replace("\n", " ").Trim());
            }

            if (row.Length > columnCount)
            {
                builder.Append("\t…");
            }

            return builder.ToString();
        }

        private static string Truncate(string text, int maxChars, string suffix) // 截断并追加说明
        {
            if (string.IsNullOrEmpty(text) || maxChars <= 0)
            {
                return string.Empty;
            }

            if (text.Length <= maxChars)
            {
                return text;
            }

            string marker = suffix ?? string.Empty;
            int cut = Math.Max(0, maxChars - marker.Length);

            return text.Substring(0, cut) + marker;
        }

        private static string Shorten(string text, int maxChars) // 供上下文摘录的异常信息截断使用
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            string singleLine = text.Replace("\r", " ").Replace("\n", " ").Trim();

            return singleLine.Length <= maxChars ? singleLine : singleLine.Substring(0, maxChars) + "…";
        }
    }
}
