using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Text;

namespace MSIFAITOOLS.Services
{
    /// <summary>
    /// 【CMD 分析】第 5 步 部品コード正規化 要更新的一行：
    /// 用「页码 + 番号 + 原部品コード」定位，把「部品コード」换成 <see cref="NewPartCode"/>。
    /// 原部品コード 必须一起带着 —— 它是定位键的一部分，换掉以后就找不回来了。
    /// </summary>
    internal sealed class PartCodeUpdate
    {
        public PartCodeUpdate(int page, int number, string oldPartCode, string newPartCode)
        {
            Page = page;
            Number = number;
            OldPartCode = oldPartCode ?? string.Empty;
            NewPartCode = newPartCode ?? string.Empty;
        }

        /// <summary>页码（定位键）。</summary>
        public int Page { get; private set; }

        /// <summary>番号（定位键）。</summary>
        public int Number { get; private set; }

        /// <summary>原来的部品コード（定位键，也是 WHERE 条件）。</summary>
        public string OldPartCode { get; private set; }

        /// <summary>正規化后的部品コード（写进去的值）。</summary>
        public string NewPartCode { get; private set; }
    }

    /// <summary>
    /// 部品基本信息表的 SQLite 仓储。
    ///
    /// <para>
    /// <b>数据库文件放在「所选 PDF 文件夹」里，跟着图纸走</b>：
    /// <c>&lt;PDF 文件夹&gt;\AiAppData\MSIF_Parts.db</c>（= 分解输出根目录下的 <c>MSIF_Parts.db</c>）。
    /// 一个图纸文件夹（一个项目）一份库，拷走文件夹就带走了全部部品数据，
    /// 也不会出现「换了一台机器 / 换了一个项目，看到的还是别的项目的部品」。
    /// 路径由调用方用 <see cref="ResolveDatabasePath(string)"/> 按分解输出目录算出后传进来。
    /// </para>
    ///
    /// <para>
    /// 兜底：还没有分解输出目录时退回 <b>&lt;程序目录&gt;\Data\MSIF_Parts.db</b>（旧位置）。
    /// <see cref="DatabasePathSettingKey"/>（App.config 的 <c>PartDatabasePath</c>）可以覆盖：
    /// 绝对路径 = 固定用那个文件；相对路径 = 相对 <c>AiAppData</c>（没有输出目录时相对程序目录）。
    /// </para>
    ///
    /// <para>
    /// 旧版本把库建在 <c>&lt;程序目录&gt;\Data\MSIF_Parts.db</c>：新位置还没有库时，
    /// 打开前会把旧库（含 <c>-wal</c> / <c>-shm</c>）<b>自动复制</b>过去，已登录的数据不会“消失”。
    /// </para>
    /// </summary>
    internal sealed class PartBasicInfoRepository : IDisposable
    {
        /// <summary>数据库默认文件名。</summary>
        public const string DefaultDatabaseFileName = "MSIF_Parts.db";

        /// <summary>
        /// 旧位置的子文件夹名（&lt;程序目录&gt;\Data\MSIF_Parts.db）。
        /// 只在「没有分解输出目录」和「把旧库迁移到新位置」时用到。
        /// </summary>
        public const string DefaultDatabaseFolderName = "Data";

        /// <summary>部品基本信息表名。</summary>
        public const string TableName = "部品基本信息";

        /// <summary>App.config 中指定数据库路径的键名。</summary>
        public const string DatabasePathSettingKey = "PartDatabasePath";

        /// <summary>唯一索引名：図番 + 页码 + 番号 + 部品コード（同一番号でも部品コードが違えば別行）。</summary>
        public const string UniqueIndexName = "ux_部品基本信息_図番_页码_番号_部品コード";

        /// <summary>旧版唯一索引名（図番 + 页码 + 番号）。打开数据库时删除并升级成 <see cref="UniqueIndexName"/>。</summary>
        public const string LegacyUniqueIndexName = "ux_部品基本信息_図番_页码_番号";

        /// <summary>
        /// 表的全部列（顺序 = 新建数据库时的列顺序 = 插入语句的参数顺序）。
        /// 前 16 列是业务必需列：番号 / 部材名 / 部品名 / 区分 / 数量 / 切断寸法 / 部品コード /
        /// 参照元 / H下限 / H上限 / W下限 / W上限 / 使い分け / 特注 / 見込み / 切断公式
        /// （画面也按这个顺序优先显示；見込み / 切断公式 是 加工図 专用），后面是辅助列。
        /// </summary>
        private static readonly string[] ColumnNames = new string[]
        {
            "番号", "部材名", "部材名AI推荐", "部品名", "区分", "数量", "切断寸法", "部品コード", "参照元",
            "H下限", "H上限", "W下限", "W上限", "使い分け", "特注",
            MitokomiColumnName, CutFormulaColumnName,
            "図番", "页码", "部品図番", "基本寸法", "校验状态", "备注", "数据来源",
            "来源表格文件", "来源PDF", "登录时间"
        };

        /// <summary>「数据来源」列名（后加的可选列，打开旧数据库时自动补上）。</summary>
        public const string SourceKindColumnName = "数据来源";

        /// <summary>「参照元」列名（旧名「来源标识」：老数据库打开时改成这个名字，数据保留）。</summary>
        public const string SourceTagColumnName = "参照元";

        /// <summary>
        /// 「図番」列名：PDF 文件名去扩展名，<b>可能带着図面タイトル</b>
        /// （<c>H453U10001アセンブリ図</c>）。定位用的键，不要截断；
        /// 「参照元」只写它的前 <see cref="ReferenceTagLength"/> 位。
        /// </summary>
        public const string DrawingNoColumnName = "図番";

        /// <summary>
        /// 「参照元」写几位図番：<b>前 10 位</b>（例 <c>H310U10022</c>）。
        /// <para>
        /// PDF 文件名常见写法是「図番 + 図面タイトル」（<c>H453U10001アセンブリ図.pdf</c>、
        /// <c>H467U10006_V片引戸 枠 …要領図（Ａ､Ｍ部）.PDF</c>），図番 本身固定 10 位，
        /// 后面的标题不属于図番。所以「参照元」只取文件名去扩展名后的前 10 位
        /// （见 <see cref="ResolveReferenceTag"/>）。
        /// </para>
        /// </summary>
        public const int ReferenceTagLength = 10;

        /// <summary>
        /// 「来源表格文件」列名：写的是来源文件的完整路径。
        /// 【CMD 分析】第 4 步（特注品.json 部品追加）写的是该図番的 <c>特注品.csv</c>，
        /// 【AI 分析】的特注品数量设定就按这个路径定位要改「数量」的行。
        /// </summary>
        public const string SourceFileColumnName = "来源表格文件";

        /// <summary>旧版「来源标识」列名（只在升级老数据库识别旧列时用）。</summary>
        public const string LegacySourceTagColumnName = "来源标识";

        /// <summary>「部材名」列名（后加的可选列，打开旧数据库时自动补上；空值由 <see cref="NormalizeReferenceColumns"/> 补成「その他」）。</summary>
        public const string MemberNameColumnName = "部材名";

        /// <summary>
        /// 「部材名AI推荐」列名（后加的可选列，打开旧数据库时自动补上）。
        /// <para>
        /// <b>历史残留</b>：以前的【AI 分析】会把为「アッセンブリ図」行推荐的部材名写进这一列，
        /// 该机能已删除（画面上也不再表示）。列定义 / 读写保留只为兼容老数据库（老数据原值保留），
        /// 不再有业务逻辑使用（见 <see cref="PartBasicInfo.MemberNameAiSuggestion"/>）。
        /// </para>
        /// </summary>
        public const string MemberNameAiColumnName = "部材名AI推荐";

        /// <summary>「区分」列名（旧名「枠区分」：老数据库打开时改成这个名字，数据保留）。</summary>
        public const string FrameKindColumnName = "区分";

        /// <summary>旧版「枠区分」列名（只在升级老数据库识别旧列时用）。</summary>
        public const string LegacyFrameKindColumnName = "枠区分";

        /// <summary>「数量」列名（旧名「員数」：老数据库打开时改成这个名字，数据保留）。</summary>
        public const string QuantityColumnName = "数量";

        /// <summary>旧版「員数」列名（只在升级老数据库识别旧列时用）。</summary>
        public const string LegacyQuantityColumnName = "員数";

        /// <summary>「H下限」列名（后加的可选列）。</summary>
        public const string HeightMinColumnName = "H下限";

        /// <summary>「H上限」列名（后加的可选列）。</summary>
        public const string HeightMaxColumnName = "H上限";

        /// <summary>「W下限」列名（后加的可选列）。</summary>
        public const string WidthMinColumnName = "W下限";

        /// <summary>「W上限」列名（后加的可选列）。</summary>
        public const string WidthMaxColumnName = "W上限";

        /// <summary>「部品コード」列名（第 6 步用它在拾い出し表里找同一个部品）。</summary>
        public const string PartCodeColumnName = "部品コード";

        /// <summary>「使い分け」列名（后加的可选列；第 6 步按拾い出し表自动填）。</summary>
        public const string UsageKindColumnName = "使い分け";

        /// <summary>「特注」列名（后加的可选列；第 4 步把 classify\特注品.json 的「追加対応特注寸法」写在这里）。</summary>
        public const string SpecialNoteColumnName = "特注";

        /// <summary>
        /// 「見込み」列名（后加的可选列）：<b>加工図</b> 专用 —— 加工図 的見込み表（表头含「見込み」）的
        /// 第一列（<c>NC95</c> / <c>NC115</c> …）。其它图纸留空。
        /// </summary>
        public const string MitokomiColumnName = "見込み";

        /// <summary>
        /// 「切断公式」列名（后加的可选列）：<b>加工図</b> 专用 —— 加工図 的見込み表里表头为
        /// 「切断公式」的那一列（没有这一列时留空，画面上手工填）。其它图纸留空。
        /// </summary>
        public const string CutFormulaColumnName = "切断公式";

        /// <summary>插入语句（列名与参数名共用 <see cref="ColumnNames"/>，避免两处不一致）。</summary>
        private static readonly string InsertSql = BuildInsertSql();


        private readonly string _databasePath;
        private readonly SQLiteConnection _connection;

        /// <summary>
        /// 最近一次打开数据库时的迁移说明（把旧位置的库复制到新位置时非空），供界面打印到日志。
        /// </summary>
        public static string LastMigrationMessage { get; private set; }

        /// <summary>
        /// 打开（不存在时创建）数据库并确保表结构存在。
        /// </summary>
        /// <param name="databasePath">数据库文件完整路径；为空时使用 <see cref="ResolveDatabasePath()"/>。</param>
        public PartBasicInfoRepository(string databasePath)
        {
            _databasePath = string.IsNullOrWhiteSpace(databasePath)
                ? ResolveDatabasePath()
                : databasePath.Trim();

            LastMigrationMessage = string.Empty;

            string folder = Path.GetDirectoryName(_databasePath);

            if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
            }

            // 旧版本把库放在 <程序目录>\Data 下：新位置还没有库时先把旧库搬一份过来，
            // 否则换了位置以后已登录的部品全部“看不见”（实际上还在旧文件里）
            CopyLegacyDatabase(_databasePath);

            SQLiteConnectionStringBuilder builder = new SQLiteConnectionStringBuilder();
            builder.DataSource = _databasePath;
            builder.FailIfMissing = false;
            builder.ForeignKeys = true;

            _connection = new SQLiteConnection(builder.ToString());
            _connection.Open();

            EnsureSchema();
        }

        /// <summary>数据库文件的完整路径。</summary>
        public string DatabasePath
        {
            get { return _databasePath; }
        }

        /// <summary>
        /// 旧位置（&lt;程序目录&gt;\Data\MSIF_Parts.db）的完整路径。
        /// </summary>
        public static string LegacyDatabasePath
        {
            get
            {
                return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, DefaultDatabaseFolderName,
                    DefaultDatabaseFileName);
            }
        }

        /// <summary>
        /// 解析数据库路径（没有分解输出目录时用）：App.config 的 <c>PartDatabasePath</c>
        /// （绝对路径原样用；相对路径按程序目录）→ 默认 &lt;程序目录&gt;\Data\MSIF_Parts.db。
        /// </summary>
        public static string ResolveDatabasePath()
        {
            return ResolveDatabasePath(null);
        }

        /// <summary>
        /// 解析数据库路径：<b>默认放在分解输出根目录（&lt;PDF 文件夹&gt;\AiAppData）下的 MSIF_Parts.db</b>。
        /// <para>
        /// ① App.config 的 <c>PartDatabasePath</c> 写了绝对路径 → 一律用它（明确指定的优先级最高）；
        /// ② 写了相对路径 → 相对 <paramref name="dataDirectory"/>（没有时相对程序目录）；
        /// ③ 没写 → <paramref name="dataDirectory"/> 非空时 <c>&lt;dataDirectory&gt;\MSIF_Parts.db</c>，
        ///    为空时退回旧位置 &lt;程序目录&gt;\Data\MSIF_Parts.db。
        /// </para>
        /// </summary>
        /// <param name="dataDirectory">分解输出根目录（&lt;PDF 文件夹&gt;\AiAppData）；为空表示还不知道。</param>
        public static string ResolveDatabasePath(string dataDirectory)
        {
            string configured = ReadConfiguredDatabasePath();
            string baseDirectory = string.IsNullOrWhiteSpace(dataDirectory)
                ? AppDomain.CurrentDomain.BaseDirectory
                : dataDirectory.Trim();

            if (!string.IsNullOrWhiteSpace(configured))
            {
                return Path.IsPathRooted(configured)
                    ? configured
                    : Path.Combine(baseDirectory, configured);
            }

            if (!string.IsNullOrWhiteSpace(dataDirectory))
            {
                return Path.Combine(baseDirectory, DefaultDatabaseFileName);
            }

            return LegacyDatabasePath;
        }

        /// <summary>读 App.config 的 <c>PartDatabasePath</c>（没写 / 读不到时返回 null）。</summary>
        private static string ReadConfiguredDatabasePath()
        {
            try
            {
                string configured = ConfigurationManager.AppSettings[DatabasePathSettingKey];

                if (string.IsNullOrWhiteSpace(configured))
                {
                    return null;
                }

                string value = configured.Trim();

                // 老版本的默认值是 Data\MSIF_Parts.db（意思是「程序目录\Data\MSIF_Parts.db」）。
                // 现在相对路径按 AiAppData 解释，照读会建到 AiAppData\Data\MSIF_Parts.db，
                // 所以这条旧默认值当作「没配置」，直接用新默认位置（AiAppData\MSIF_Parts.db）
                string legacyDefault = Path.Combine(DefaultDatabaseFolderName, DefaultDatabaseFileName);

                if (string.Equals(value.Replace('/', '\\'), legacyDefault, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                return value;
            }
            catch (ConfigurationErrorsException)
            {
                return null;
            }
        }

        /// <summary>
        /// 目标位置还没有数据库、而旧位置（&lt;程序目录&gt;\Data）有时，把旧库复制过去（含 -wal / -shm），
        /// 让升级前登录的部品数据跟着走。已经存在 / 同一个文件 / 复制失败时什么都不做（失败就建新库）。
        /// <para>
        /// <b>只迁移一次</b>：复制成功后会在旧库旁边写一个 <c>MSIF_Parts.db.migrated</c> 标记，
        /// 以后再选别的图纸文件夹（= 另一个项目的库）时不再重复复制，
        /// 否则会把 A 项目的部品数据塞进 B 项目的库里。
        /// </para>
        /// </summary>
        private static void CopyLegacyDatabase(string databasePath)
        {
            try
            {
                string legacyPath = LegacyDatabasePath;

                if (!File.Exists(legacyPath) || File.Exists(databasePath))
                {
                    return;
                }

                if (string.Equals(Path.GetFullPath(legacyPath), Path.GetFullPath(databasePath),
                    StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                string markerPath = legacyPath + ".migrated";

                if (File.Exists(markerPath))
                {
                    return;
                }

                File.Copy(legacyPath, databasePath, false);

                // WAL 模式下最新的事务可能还在 -wal / -shm 里，一起带走
                foreach (string suffix in new string[] { "-wal", "-shm" })
                {
                    string source = legacyPath + suffix;

                    if (File.Exists(source))
                    {
                        File.Copy(source, databasePath + suffix, true);
                    }
                }

                LastMigrationMessage = string.Format(
                    "旧数据库已复制到新位置：{0} → {1}（原来放在程序目录下，现在跟着图纸文件夹走；" +
                    "只复制这一次，写入了 {2}）",
                    legacyPath, databasePath, Path.GetFileName(markerPath));

                File.WriteAllText(markerPath, databasePath);
            }
            catch (Exception)
            {
                // 复制不了就算了：新位置照样建新库，不影响本步骤
            }
        }

        /// <summary>
        /// 建表（已存在则跳过）并创建索引。
        ///
        /// 唯一键 = 図番 + 页码 + 番号 + 部品コード：
        /// 部品表里「下表参照」的行会被展开成多条同一番号、不同部品コード的明细
        /// （见 CadPartSplitter 的 01_アッセンブリ図_部品機能情報.csv，旧名 LT_STEP1.csv），
        /// 只用「図番 + 页码 + 番号」做唯一键会把它们互相顶掉。
        /// 旧版本留下的索引 <see cref="LegacyUniqueIndexName"/> 在这里删除并换成 <see cref="UniqueIndexName"/>，
        /// 已有数据库打开时自动迁移（旧索引保证旧数据在新索引下同样唯一）。
        /// 后加的列用 <see cref="EnsureColumn"/> 补（老数据库自动升级）；
        /// 改过名的列（枠区分→区分、員数→数量、来源标识→参照元）用
        /// <see cref="MigrateLegacyColumn"/> 改名，数据保留。
        /// </summary>
        private void EnsureSchema()
        {
            string createTable =
                "CREATE TABLE IF NOT EXISTS [" + TableName + "] (" +
                "[id] INTEGER PRIMARY KEY AUTOINCREMENT, " +
                "[番号] INTEGER NOT NULL, " +
                "[" + MemberNameColumnName + "] TEXT, " +
                "[" + MemberNameAiColumnName + "] TEXT, " +
                "[部品名] TEXT, " +
                "[" + FrameKindColumnName + "] TEXT, " +
                "[" + QuantityColumnName + "] TEXT, " +
                "[切断寸法] TEXT, " +
                "[部品コード] TEXT, " +
                "[" + SourceTagColumnName + "] TEXT, " +
                "[" + HeightMinColumnName + "] TEXT, " +
                "[" + HeightMaxColumnName + "] TEXT, " +
                "[" + WidthMinColumnName + "] TEXT, " +
                "[" + WidthMaxColumnName + "] TEXT, " +
                "[" + UsageKindColumnName + "] TEXT, " +
                "[" + SpecialNoteColumnName + "] TEXT, " +
                "[" + MitokomiColumnName + "] TEXT, " +
                "[" + CutFormulaColumnName + "] TEXT, " +
                "[図番] TEXT NOT NULL, " +
                "[页码] INTEGER NOT NULL DEFAULT 0, " +
                "[部品図番] TEXT, " +
                "[基本寸法] TEXT, " +
                "[校验状态] TEXT, " +
                "[备注] TEXT, " +
                "[" + SourceKindColumnName + "] TEXT, " +
                "[来源表格文件] TEXT, " +
                "[来源PDF] TEXT, " +
                "[登录时间] TEXT NOT NULL" +
                ");";

            string dropLegacyIndex = "DROP INDEX IF EXISTS [" + LegacyUniqueIndexName + "];";

            string createIndex =
                "CREATE UNIQUE INDEX IF NOT EXISTS [" + UniqueIndexName + "] ON [" + TableName +
                "] ([図番], [页码], [番号], [部品コード]);";

            using (SQLiteTransaction transaction = _connection.BeginTransaction())
            {
                Execute(createTable, transaction);

                // 老库的列改名（只改名、数据保留）：枠区分 → 区分、員数 → 数量、来源标识 → 参照元
                MigrateLegacyColumn(transaction, LegacyFrameKindColumnName, FrameKindColumnName);
                MigrateLegacyColumn(transaction, LegacyQuantityColumnName, QuantityColumnName);
                MigrateLegacyColumn(transaction, LegacySourceTagColumnName, SourceTagColumnName);

                // 连这 3 列都没有的极老库：直接补上（改名那步不会做任何事）
                EnsureColumn(transaction, FrameKindColumnName, "TEXT");
                EnsureColumn(transaction, QuantityColumnName, "TEXT");

                bool sourceKindAdded = EnsureColumn(transaction, SourceKindColumnName, "TEXT");
                bool sourceTagAdded = EnsureColumn(transaction, SourceTagColumnName, "TEXT");

                // 后加的列：老库补上即可（历史上没有这项数据，不回填）
                EnsureColumn(transaction, MemberNameColumnName, "TEXT");
                EnsureColumn(transaction, MemberNameAiColumnName, "TEXT");
                EnsureColumn(transaction, HeightMinColumnName, "TEXT");
                EnsureColumn(transaction, HeightMaxColumnName, "TEXT");
                EnsureColumn(transaction, WidthMinColumnName, "TEXT");
                EnsureColumn(transaction, WidthMaxColumnName, "TEXT");
                EnsureColumn(transaction, UsageKindColumnName, "TEXT");
                EnsureColumn(transaction, SpecialNoteColumnName, "TEXT");
                // 加工図 专用列（見込み / 切断公式）：老库打开时补上（历史上没有这项数据，不回填）
                EnsureColumn(transaction, MitokomiColumnName, "TEXT");
                EnsureColumn(transaction, CutFormulaColumnName, "TEXT");

                if (sourceKindAdded)
                {
                    // 刚补的列：按「来源表格文件」把老数据的来源回填一次
                    BackfillSourceKind(transaction);
                }

                if (sourceTagAdded)
                {
                    // 刚补的列：先按「数据来源」换算，再按「来源表格文件」兜底
                    BackfillSourceTag(transaction);
                }

                // 统一「参照元 = 図番 前 10 位」「部材名 空 → その他」（老数据也一起对齐，可重复执行）
                NormalizeReferenceColumns(transaction);

                Execute(dropLegacyIndex, transaction);
                Execute(createIndex, transaction);
                transaction.Commit();
            }
        }

        /// <summary>
        /// 老数据库的列改名（只改名、数据保留）：旧列存在、且新列还不存在时执行一次。
        /// <c>ALTER TABLE ... RENAME COLUMN</c> 需要 SQLite 3.25+（本项目的 System.Data.SQLite 1.0.119 已支持）；
        /// 万一执行不了，退回「加新列 + 复制数据」，旧列留着不影响使用（唯一索引不含这些列）。
        /// </summary>
        /// <param name="legacyName">旧列名（枠区分 / 員数 / 来源标识）。</param>
        /// <param name="columnName">新列名（区分 / 数量 / 参照元）。</param>
        private void MigrateLegacyColumn(SQLiteTransaction transaction, string legacyName, string columnName)
        {
            if (string.IsNullOrEmpty(legacyName) || string.IsNullOrEmpty(columnName) ||
                string.Equals(legacyName, columnName, StringComparison.Ordinal))
            {
                return;
            }

            if (!ColumnExists(transaction, legacyName) || ColumnExists(transaction, columnName))
            {
                return;
            }

            try
            {
                Execute("ALTER TABLE [" + TableName + "] RENAME COLUMN [" + legacyName + "] TO [" +
                    columnName + "];", transaction);
            }
            catch (SQLiteException)
            {
                // 极老的 SQLite 不支持改名：加一列，再把旧列的数据复制过去
                EnsureColumn(transaction, columnName, "TEXT");
                Execute("UPDATE [" + TableName + "] SET [" + columnName + "] = [" + legacyName +
                    "] WHERE [" + columnName + "] IS NULL;", transaction);
            }
        }

        /// <summary>
        /// 给已存在的表补一个可空列（旧数据库升级用）：列已存在时什么都不做。
        /// 「数据来源」「参照元」「部材名」「H下限」等是后加的列，老数据库（本版本之前建的表）打开时在这里补上，
        /// 老数据该列保持 NULL，来源相关的列随后由 <see cref="BackfillSourceKind"/> /
        /// <see cref="BackfillSourceTag"/> 按来源文件（或已填好的「数据来源」）推断填值。
        /// </summary>
        /// <returns>true = 本次新加了列。</returns>
        private bool EnsureColumn(SQLiteTransaction transaction, string columnName, string columnType)
        {
            if (ColumnExists(transaction, columnName))
            {
                return false;
            }

            Execute("ALTER TABLE [" + TableName + "] ADD COLUMN [" + columnName + "] " + columnType + ";",
                transaction);

            return true;
        }

        /// <summary>判断表里是否已有指定列（用 PRAGMA table_info 取列清单）。</summary>
        private bool ColumnExists(SQLiteTransaction transaction, string columnName)
        {
            using (SQLiteCommand command = new SQLiteCommand(
                "PRAGMA table_info([" + TableName + "]);", _connection, transaction))
            {
                using (SQLiteDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        // PRAGMA table_info 的第 2 列（ordinal 1）是列名
                        if (!reader.IsDBNull(1) &&
                            string.Equals(reader.GetString(1), columnName, StringComparison.Ordinal))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// 补上「数据来源」列后，按「来源表格文件」把老数据的来源回填一次（只填空值）。
        /// 规则与写入时的取值一致：<c>02_要領図_部品機能情報.csv</c>（旧名 <c>LT_STEP2.csv</c>）→ 要領図；
        /// <c>01_アッセンブリ図_部品機能情報.csv</c>（旧名 <c>LT_STEP1.csv</c>）→ アッセンブリ図；
        /// <c>01_基本図_部品機能情報.csv</c> / <c>tables\table_NN.csv</c> → 基本図；
        /// <c>plu_table.txt</c> → AI 分析。认不出来的（手工录入等）保持空。
        /// </summary>
        private void BackfillSourceKind(SQLiteTransaction transaction)
        {
            FillColumnBySourceFile(transaction, SourceKindColumnName, PartSourceKind.CmdYoryo,
                CmdInstructionPartCollector.YoryoPartFileName,
                CmdInstructionPartCollector.LegacyYoryoPartFileName);

            FillColumnBySourceFile(transaction, SourceKindColumnName, PartSourceKind.CmdAssembly,
                CmdPartAnalyzer.LtStep1FileName,
                CmdPartAnalyzer.LegacyLtStep1FileName);

            // 基本図 的部品表：新分解结果是 tables\table_NN.csv，
            // 老分解结果 / 手工准备的是 01_基本図_部品機能情報.csv（两种都认）
            FillColumnBySourceFile(transaction, SourceKindColumnName, PartSourceKind.CmdBasic,
                CmdPartAnalyzer.BasicStep1FileName,
                CmdPartAnalyzer.TablesFolderName + "\\table_");

            FillColumnBySourceFile(transaction, SourceKindColumnName, PartSourceKind.AiAnalysis,
                "plu_table.txt");
        }

        /// <summary>
        /// 补上「参照元」列后回填老数据（只填空值）：先按已有的「数据来源」换算（最准确），
        /// 仍是空的行再按「来源表格文件」推断（与 <see cref="BackfillSourceKind"/> 同一套规则）。
        /// </summary>
        private void BackfillSourceTag(SQLiteTransaction transaction)
        {
            FillColumnBySourceKind(transaction, SourceTagColumnName, PartSourceTag.CmdYoryo,
                PartSourceKind.CmdYoryo);

            FillColumnBySourceKind(transaction, SourceTagColumnName, PartSourceTag.CmdAssembly,
                PartSourceKind.CmdAssembly);

            FillColumnBySourceKind(transaction, SourceTagColumnName, PartSourceTag.AiAnalysis,
                PartSourceKind.AiAnalysis);

            FillColumnBySourceKind(transaction, SourceTagColumnName, PartSourceTag.Manual,
                PartSourceKind.Manual);

            FillColumnBySourceFile(transaction, SourceTagColumnName, PartSourceTag.CmdYoryo,
                CmdInstructionPartCollector.YoryoPartFileName,
                CmdInstructionPartCollector.LegacyYoryoPartFileName);

            FillColumnBySourceFile(transaction, SourceTagColumnName, PartSourceTag.CmdAssembly,
                CmdPartAnalyzer.LtStep1FileName,
                CmdPartAnalyzer.LegacyLtStep1FileName);

            FillColumnBySourceFile(transaction, SourceTagColumnName, PartSourceTag.AiAnalysis,
                "plu_table.txt");
        }

        /// <summary>
        /// 把「来源表格文件」路径里含任一文件名的行，其空的 <paramref name="columnName"/> 填成
        /// <paramref name="value"/>（只填空值，可重复执行）。
        /// </summary>
        private void FillColumnBySourceFile(SQLiteTransaction transaction, string columnName, string value,
            params string[] fileNames)
        {
            StringBuilder sql = new StringBuilder();

            sql.Append("UPDATE [").Append(TableName).Append("] SET [").Append(columnName)
               .Append("] = @value WHERE [").Append(columnName).Append("] IS NULL AND (");

            for (int index = 0; index < fileNames.Length; index++)
            {
                if (index > 0)
                {
                    sql.Append(" OR ");
                }

                sql.Append("[来源表格文件] LIKE @name").Append(index.ToString(CultureInfo.InvariantCulture));
            }

            sql.Append(");");

            using (SQLiteCommand command = new SQLiteCommand(sql.ToString(), _connection, transaction))
            {
                command.Parameters.Add(new SQLiteParameter("@value", value));

                for (int index = 0; index < fileNames.Length; index++)
                {
                    // 用参数（而不是拼接）传文件名，避免 LIKE 通配符被文件名影响
                    command.Parameters.Add(new SQLiteParameter(
                        "@name" + index.ToString(CultureInfo.InvariantCulture),
                        "%" + fileNames[index] + "%"));
                }

                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// 把「数据来源」等于 <paramref name="sourceKind"/> 的行，其空的 <paramref name="columnName"/>
        /// 填成 <paramref name="value"/>（只填空值，可重复执行）。
        /// </summary>
        private void FillColumnBySourceKind(SQLiteTransaction transaction, string columnName, string value,
            string sourceKind)
        {
            string sql = "UPDATE [" + TableName + "] SET [" + columnName + "] = @value " +
                "WHERE [" + columnName + "] IS NULL AND [" + SourceKindColumnName + "] = @sourceKind;";

            using (SQLiteCommand command = new SQLiteCommand(sql, _connection, transaction))
            {
                command.Parameters.Add(new SQLiteParameter("@value", value));
                command.Parameters.Add(new SQLiteParameter("@sourceKind", sourceKind));
                command.ExecuteNonQuery();
            }
        }

        private static string BuildInsertSql()
        {
            StringBuilder builder = new StringBuilder();

            builder.Append("INSERT OR REPLACE INTO [").Append(TableName).Append("] (");

            for (int index = 0; index < ColumnNames.Length; index++)
            {
                if (index > 0)
                {
                    builder.Append(", ");
                }

                builder.Append('[').Append(ColumnNames[index]).Append(']');
            }

            builder.Append(") VALUES (");

            for (int index = 0; index < ColumnNames.Length; index++)
            {
                if (index > 0)
                {
                    builder.Append(", ");
                }

                builder.Append('@').Append(ColumnNames[index]);
            }

            builder.Append(");");

            return builder.ToString();
        }

        /// <summary>
        /// 把一条部品基本信息绑到 <see cref="InsertSql"/> 的参数上。
        /// 参数名 = 列名（顺序见 <see cref="ColumnNames"/>），新增列时只改这里 + <see cref="ColumnNames"/>。
        /// <para>
        /// 「部材名」「部品名」写库前统一转成<b>半角片假名</b>
        /// （<see cref="JapaneseTextConverter.ToHalfWidthKatakana"/>）：全角 <c>上レール</c> 存成 <c>上ﾚｰﾙ</c>、
        /// <c>カバー</c> 存成 <c>ｶﾊﾞｰ</c>。画面 / 保存 Excel 读的是库里的值，所以显示的也是半角。
        /// 平假名 / 汉字 / 英数 / 标点不转换。
        /// </para>
        /// </summary>
        private static void BindInsertParameters(SQLiteCommand command, PartBasicInfo part, string drawingNo,
            string loginTime)
        {
            command.Parameters["@図番"].Value = drawingNo;
            command.Parameters["@页码"].Value = part.Page;
            command.Parameters["@番号"].Value = part.Number;
            command.Parameters["@部材名"].Value =
                JapaneseTextConverter.ToHalfWidthKatakana(ResolveMemberName(part.MemberName));
            command.Parameters["@部材名AI推荐"].Value = part.MemberNameAiSuggestion ?? string.Empty;
            command.Parameters["@部品名"].Value = JapaneseTextConverter.ToHalfWidthKatakana(part.PartName);
            command.Parameters["@区分"].Value = part.FrameKind;
            command.Parameters["@数量"].Value = part.Quantity;
            command.Parameters["@切断寸法"].Value = part.CutSize;
            command.Parameters["@部品コード"].Value = part.PartCode;
            // 「参照元」：基本図 的行写「備考」的参照先（已补全前缀，见 CmdPartAnalyzer 的拆条规则）；
            // 其余行写该行「図番」的前 10 位（図番 本身固定 10 位，PDF 文件名后面跟着的図面タイトル不算，
            // 见 ReferenceTagLength）。来源分类看「数据来源」列（PartBasicInfo.SourceKind）。
            command.Parameters["@参照元"].Value = ResolveReferenceTagValue(part, drawingNo);
            command.Parameters["@H下限"].Value = part.HeightMin ?? string.Empty;
            command.Parameters["@H上限"].Value = part.HeightMax ?? string.Empty;
            command.Parameters["@W下限"].Value = part.WidthMin ?? string.Empty;
            command.Parameters["@W上限"].Value = part.WidthMax ?? string.Empty;
            command.Parameters["@使い分け"].Value = part.UsageKind ?? string.Empty;
            command.Parameters["@特注"].Value = part.SpecialNote ?? string.Empty;
            command.Parameters["@見込み"].Value = part.Mitokomi ?? string.Empty;
            command.Parameters["@切断公式"].Value = part.CutFormula ?? string.Empty;
            command.Parameters["@部品図番"].Value = part.PartDrawingNo;
            command.Parameters["@基本寸法"].Value = part.BasicSize;
            command.Parameters["@校验状态"].Value = part.VerifyStatus;
            command.Parameters["@备注"].Value = part.Remark;
            command.Parameters["@数据来源"].Value = part.SourceKind ?? string.Empty;
            command.Parameters["@来源表格文件"].Value = part.SourceFile;
            command.Parameters["@来源PDF"].Value = part.PdfFile;
            command.Parameters["@登录时间"].Value = loginTime;
        }

        /// <summary>
        /// 写库时的「参照元」：
        /// <list type="bullet">
        ///   <item><b>基本図 的行</b>（数据来源 = <see cref="PartSourceKind.CmdBasic"/>）：写
        ///     <see cref="PartBasicInfo.SourceTag"/> 里的<b>参照先</b>（部品表「備考」列，已补全前缀）——
        ///     这就是最终 Excel 的「参照先」；</item>
        ///   <item><b>加工図 的行</b>（数据来源 = <see cref="PartSourceKind.CmdMachining"/>）：与基本図 一样写
        ///     画面「参照先」（<see cref="PartBasicInfo.SourceTag"/>）的值，没有值时按図番 前 10 位兜底；</item>
        ///   <item>其余行（含基本図 / 加工図 但没有参照先的行）：写该行「図番」的前
        ///     <see cref="ReferenceTagLength"/> 位（<see cref="ResolveReferenceTag"/>）；図番 为空时原样写
        ///     <see cref="PartBasicInfo.SourceTag"/>。</item>
        /// </list>
        /// </summary>
        private static string ResolveReferenceTagValue(PartBasicInfo part, string drawingNo)
        {
            // 基本図：「参照元」= 備考 的参照先（拆条时每条一个，见 CmdPartAnalyzer.SplitReferenceTagRows）；
            // 加工図：画面「参照先」的值（没有时按図番 前 10 位兜底，与基本図 的写法一致）
            if (part != null &&
                (string.Equals(part.SourceKind, PartSourceKind.CmdBasic, StringComparison.Ordinal) ||
                 string.Equals(part.SourceKind, PartSourceKind.CmdMachining, StringComparison.Ordinal)) &&
                !string.IsNullOrWhiteSpace(part.SourceTag))
            {
                return part.SourceTag.Trim();
            }

            if (string.IsNullOrWhiteSpace(drawingNo))
            {
                return part == null ? string.Empty : part.SourceTag ?? string.Empty;
            }

            return ResolveReferenceTag(drawingNo);
        }

        /// <summary>
        /// 「部材名」为空（NULL / 空串 / 只有空白）时返回 <see cref="PartBasicInfo.MemberNameFallback"/>＝「その他」，
        /// 否则返回去掉首尾空白的原值。写库前统一走这里，保证画面上不会出现空的「部材名」。
        /// </summary>
        private static string ResolveMemberName(string memberName)
        {
            return string.IsNullOrWhiteSpace(memberName)
                ? PartBasicInfo.MemberNameFallback
                : memberName.Trim();
        }

        /// <summary>
        /// 把已有数据对齐到「参照元 = 図番 的前 10 位」「部材名 空 → その他」（可重复执行，第二次不会再改任何行）：
        /// <list type="number">
        ///   <item>「参照元」不等于「図番 前 10 位」的行改成该行的「図番 前 10 位」——
        ///         以前这里写的是 要領図 / アッセンブリ図 / 特注品.json（旧简称 tz.json）之类的来源简称，
        ///         后来改成整条図番（PDF 文件名去扩展名，带着図面タイトル），
        ///         现在只留前 10 位（図番 本身的位数，见 <see cref="ReferenceTagLength"/>）；
        ///         来源分类看「数据来源」列；</item>
        ///   <item><b>基本図 的行</b>（数据来源 = <see cref="PartSourceKind.CmdBasic"/>）的「参照元」
        ///         是部品表「備考」的<b>参照先</b>（如 <c>H310C10011</c>），<b>不</b>改成図番；
        ///         <b>加工図 的行</b>（数据来源 = <see cref="PartSourceKind.CmdMachining"/>）的「参照元」
        ///         同理（画面「参照先」的值）；这两类只有参照元为空时才补成図番前 10 位；</item>
        ///   <item>「部材名」为 NULL / 空串 / 只有空白的行补成 <see cref="PartBasicInfo.MemberNameFallback"/>。</item>
        /// </list>
        /// 发生在 <see cref="EnsureSchema"/> 里，所以老数据库一打开就对齐，画面上不会再看到旧值。
        /// </summary>
        private void NormalizeReferenceColumns(SQLiteTransaction transaction)
        {
            // SQLite 的 SUBSTR 按字符数算，図番 是半角英数字，前 10 位就是図番 本身
            string drawingNoPrefix = "SUBSTR(IFNULL([" + DrawingNoColumnName + "], ''), 1, " +
                ReferenceTagLength.ToString(CultureInfo.InvariantCulture) + ")";

            // 基本図 的行「参照元」= 部品表「備考」的参照先（不是図番）、加工図 的行 = 画面「参照先」，
            // 都不能被覆盖：只把「参照元 ≠ 図番前 10 位」且「不是（基本図 / 加工図 且参照元非空）」的行对齐
            Execute("UPDATE [" + TableName + "] SET [" + SourceTagColumnName + "] = " + drawingNoPrefix +
                " WHERE IFNULL([" + SourceTagColumnName + "], '') <> " + drawingNoPrefix +
                " AND (IFNULL([" + SourceKindColumnName + "], '') NOT IN ('" + PartSourceKind.CmdBasic +
                "', '" + PartSourceKind.CmdMachining +
                "') OR IFNULL(TRIM([" + SourceTagColumnName + "]), '') = '');", transaction);

            Execute("UPDATE [" + TableName + "] SET [" + MemberNameColumnName + "] = '" +
                PartBasicInfo.MemberNameFallback + "' WHERE IFNULL(TRIM(REPLACE([" +
                MemberNameColumnName + "], char(12288), ' ')), '') = '';", transaction);
        }

        private void Execute(string sql, SQLiteTransaction transaction)
        {
            using (SQLiteCommand command = new SQLiteCommand(sql, _connection, transaction))
            {
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// 登录一批部品基本信息（同一 図番 + 页码 + 番号 覆盖旧值），返回实际写入条数。
        /// 「部材名」「部品名」写库前会转成半角片假名（见 <see cref="BindInsertParameters"/>）。
        /// </summary>
        /// <param name="drawingNo">図番（PDF 文件名去扩展名）。</param>
        /// <param name="parts">要写入的部品基本信息。</param>
        public int Save(string drawingNo, IList<PartBasicInfo> parts)
        {
            if (string.IsNullOrWhiteSpace(drawingNo))
            {
                throw new ArgumentException("図番不能为空。", nameof(drawingNo));
            }

            if (parts == null || parts.Count == 0)
            {
                return 0;
            }

            string loginTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            string key = drawingNo.Trim();
            int written = 0;

            using (SQLiteTransaction transaction = _connection.BeginTransaction())
            {
                // 同一図番先清空，保证本次结果完整覆盖上次结果（避免残留旧行）
                using (SQLiteCommand deleteCommand = new SQLiteCommand(
                    "DELETE FROM [" + TableName + "] WHERE [図番] = @図番;", _connection, transaction))
                {
                    deleteCommand.Parameters.Add(new SQLiteParameter("@図番", key));
                    deleteCommand.ExecuteNonQuery();
                }

                using (SQLiteCommand command = new SQLiteCommand(InsertSql, _connection, transaction))
                {
                    foreach (string column in ColumnNames)
                    {
                        command.Parameters.Add(new SQLiteParameter("@" + column));
                    }

                    foreach (PartBasicInfo part in parts)
                    {
                        BindInsertParameters(command, part, key, loginTime);

                        written += command.ExecuteNonQuery();
                    }
                }

                transaction.Commit();
            }

            return written;
        }

        /// <summary>
        /// 用给定内容整体替换某図番的部品明细（供画面手工编辑后保存）。
        /// 与 <see cref="Save"/> 的区别：本次未修改的行保留原「登录时间」，新增行才写入当前时间；
        /// <paramref name="parts"/> 为空表示清空该図番的全部明细。
        /// </summary>
        /// <param name="drawingNo">図番（PDF 文件名去扩展名）。</param>
        /// <param name="parts">画面上当前的部品明细（全部行）。</param>
        /// <returns>实际写入的条数。</returns>
        public int ReplaceByDrawing(string drawingNo, IList<PartBasicInfo> parts)
        {
            if (string.IsNullOrWhiteSpace(drawingNo))
            {
                throw new ArgumentException("図番不能为空。", nameof(drawingNo));
            }

            string key = drawingNo.Trim();
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            int written = 0;

            using (SQLiteTransaction transaction = _connection.BeginTransaction())
            {
                // 先清空该図番，保证画面上的删除操作真正生效（避免残留旧行）
                using (SQLiteCommand deleteCommand = new SQLiteCommand(
                    "DELETE FROM [" + TableName + "] WHERE [図番] = @図番;", _connection, transaction))
                {
                    deleteCommand.Parameters.Add(new SQLiteParameter("@図番", key));
                    deleteCommand.ExecuteNonQuery();
                }

                if (parts != null && parts.Count > 0)
                {
                    using (SQLiteCommand command = new SQLiteCommand(InsertSql, _connection, transaction))
                    {
                        foreach (string column in ColumnNames)
                        {
                            command.Parameters.Add(new SQLiteParameter("@" + column));
                        }

                        foreach (PartBasicInfo part in parts)
                        {
                            if (part == null)
                            {
                                continue;
                            }

                            string loginTime = string.IsNullOrWhiteSpace(part.LoginTime)
                                ? now
                                : part.LoginTime.Trim();

                            BindInsertParameters(command, part, key, loginTime);

                            written += command.ExecuteNonQuery();
                        }
                    }
                }

                transaction.Commit();
            }

            return written;
        }

        /// <summary>统计指定図番已经登录的条数。</summary>
        public int Count(string drawingNo)
        {
            string sql = "SELECT COUNT(1) FROM [" + TableName + "] WHERE [図番] = @図番;";

            using (SQLiteCommand command = new SQLiteCommand(sql, _connection))
            {
                command.Parameters.Add(new SQLiteParameter("@図番", (drawingNo ?? string.Empty).Trim()));

                object result = command.ExecuteScalar();

                return result == null || result == DBNull.Value
                    ? 0
                    : Convert.ToInt32(result, CultureInfo.InvariantCulture);
            }
        }

        /// <summary>统计表内全部条数。</summary>
        public int CountAll()
        {
            string sql = "SELECT COUNT(1) FROM [" + TableName + "];";

            using (SQLiteCommand command = new SQLiteCommand(sql, _connection))
            {
                object result = command.ExecuteScalar();

                return result == null || result == DBNull.Value
                    ? 0
                    : Convert.ToInt32(result, CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// 只更新「使い分け」列（【CMD 分析】第 6 步 使い分け自動設定 用）。
        /// 定位键 = 図番 + 页码 + 番号 + 部品コード（与唯一索引一致），其它列一概不动，
        /// 避免整行重写把「登录时间」「校验状态」「部品名」等一起改掉。
        /// </summary>
        /// <param name="drawingNo">図番（PDF 文件名去扩展名）。</param>
        /// <param name="parts">使い分け 已设好的行（只读 <see cref="PartBasicInfo.UsageKind"/> 与定位键）。</param>
        /// <returns>实际更新的行数。</returns>
        public int UpdateUsageKinds(string drawingNo, IList<PartBasicInfo> parts)
        {
            if (string.IsNullOrWhiteSpace(drawingNo) || parts == null || parts.Count == 0)
            {
                return 0;
            }

            string key = drawingNo.Trim();
            int updated = 0;

            string sql =
                "UPDATE [" + TableName + "] SET [" + UsageKindColumnName + "] = @値 " +
                "WHERE [図番] = @図番 AND [页码] = @页码 AND [番号] = @番号 AND [" +
                PartCodeColumnName + "] = @部品コード;";

            using (SQLiteTransaction transaction = _connection.BeginTransaction())
            {
                using (SQLiteCommand command = new SQLiteCommand(sql, _connection, transaction))
                {
                    command.Parameters.Add(new SQLiteParameter("@値"));
                    command.Parameters.Add(new SQLiteParameter("@図番"));
                    command.Parameters.Add(new SQLiteParameter("@页码"));
                    command.Parameters.Add(new SQLiteParameter("@番号"));
                    command.Parameters.Add(new SQLiteParameter("@部品コード"));

                    foreach (PartBasicInfo part in parts)
                    {
                        if (part == null || string.IsNullOrWhiteSpace(part.UsageKind))
                        {
                            continue;
                        }

                        command.Parameters["@値"].Value = part.UsageKind.Trim();
                        command.Parameters["@図番"].Value = key;
                        command.Parameters["@页码"].Value = part.Page;
                        command.Parameters["@番号"].Value = part.Number;
                        command.Parameters["@部品コード"].Value = part.PartCode ?? string.Empty;

                        updated += command.ExecuteNonQuery();
                    }
                }

                transaction.Commit();
            }

            return updated;
        }

        /// <summary>
        /// 【AI 分析 · 特注品数量设定】把「来源表格文件 = <paramref name="sourceFilePath"/>」的所有行的
        /// 「数量」改成同一个值（整份文件只有一个数量的写法：正文写着「1個追加(同梱)」的特注品）。
        /// 只改「数量」一列；路径对不上的行（アッセンブリ図 / 要領図 / AI 分析 的行）一概不动。
        /// </summary>
        /// <param name="sourceFilePath">行的「来源表格文件」值（该図番的 特注品.csv 完整路径）。</param>
        /// <param name="quantity">写进去的数量（空 / 空白时什么都不做）。</param>
        /// <returns>实际更新的行数。</returns>
        public int UpdateQuantityBySourceFile(string sourceFilePath, string quantity)
        {
            if (string.IsNullOrWhiteSpace(sourceFilePath) || string.IsNullOrWhiteSpace(quantity))
            {
                return 0;
            }

            string sql = "UPDATE [" + TableName + "] SET [" + QuantityColumnName + "] = @数量 " +
                "WHERE [" + SourceFileColumnName + "] = @来源表格文件;";

            int updated;

            using (SQLiteTransaction transaction = _connection.BeginTransaction())
            {
                using (SQLiteCommand command = new SQLiteCommand(sql, _connection, transaction))
                {
                    command.Parameters.Add(new SQLiteParameter("@数量", quantity.Trim()));
                    command.Parameters.Add(new SQLiteParameter("@来源表格文件", sourceFilePath.Trim()));

                    updated = command.ExecuteNonQuery();
                }

                transaction.Commit();
            }

            return updated;
        }

        /// <summary>
        /// 【AI 分析 · 特注品数量设定】按「来源表格文件 + 部品コード / 部品名」改「数量」（表型的逐条数量）。
        /// <para>
        /// 部品コード 在库里可能已被第 5 步正规化成 <c>MEA□429</c> 这种写法，AI 给的是 Excel 原文
        /// （<c>MEACC429</c>），所以条件里 部品コード 与 部品名 用 OR 同时匹配，任一命中即改。
        /// </para>
        /// <para>
        /// 库里的「部品名」登录时已转成<b>半角片假名</b>（见 <see cref="BindInsertParameters"/>），
        /// 而 AI 给的是 Excel 原文（多为全角），所以这里的 <paramref name="partName"/> 也先按
        /// <see cref="JapaneseTextConverter.ToHalfWidthKatakana"/> 转换一次再比较，免得对不上。
        /// </para>
        /// </summary>
        /// <param name="sourceFilePath">行的「来源表格文件」值（该図番的 特注品.csv 完整路径）。</param>
        /// <param name="partCode">部品コード（Excel 原文，可为空）。</param>
        /// <param name="partName">部品名（可为空；全角片假名会转成半角再比较）。</param>
        /// <param name="quantity">写进去的数量（空 / 空白时什么都不做）。</param>
        /// <returns>实际更新的行数。</returns>
        public int UpdateQuantityByPart(string sourceFilePath, string partCode, string partName, string quantity)
        {
            if (string.IsNullOrWhiteSpace(sourceFilePath) || string.IsNullOrWhiteSpace(quantity))
            {
                return 0;
            }

            string code = string.IsNullOrWhiteSpace(partCode) ? string.Empty : partCode.Trim();
            string name = string.IsNullOrWhiteSpace(partName)
                ? string.Empty
                : JapaneseTextConverter.ToHalfWidthKatakana(partName.Trim());

            if (code.Length == 0 && name.Length == 0)
            {
                return 0;
            }

            StringBuilder condition = new StringBuilder();

            if (code.Length > 0)
            {
                condition.Append('[').Append(PartCodeColumnName).Append("] = @部品コード");
            }

            if (name.Length > 0)
            {
                if (condition.Length > 0)
                {
                    condition.Append(" OR ");
                }

                condition.Append("[部品名] = @部品名");
            }

            string sql = "UPDATE [" + TableName + "] SET [" + QuantityColumnName + "] = @数量 " +
                "WHERE [" + SourceFileColumnName + "] = @来源表格文件 AND (" + condition + ");";

            int updated;

            using (SQLiteTransaction transaction = _connection.BeginTransaction())
            {
                using (SQLiteCommand command = new SQLiteCommand(sql, _connection, transaction))
                {
                    command.Parameters.Add(new SQLiteParameter("@数量", quantity.Trim()));
                    command.Parameters.Add(new SQLiteParameter("@来源表格文件", sourceFilePath.Trim()));

                    if (code.Length > 0)
                    {
                        command.Parameters.Add(new SQLiteParameter("@部品コード", code));
                    }

                    if (name.Length > 0)
                    {
                        command.Parameters.Add(new SQLiteParameter("@部品名", name));
                    }

                    updated = command.ExecuteNonQuery();
                }

                transaction.Commit();
            }

            return updated;
        }

        /// <summary>
        /// 只更新「部品コード」列（【CMD 分析】第 5 步 部品コード正規化 用）。
        /// 定位键 = 図番 + 页码 + 番号 + 原部品コード（与唯一索引一致），其它列一概不动。
        ///
        /// <para>
        /// 换掉部品コード 会改变定位键，所以调用方必须保证「换完以后不会和别的行撞键」——
        /// 撞键的那一行会被 SQLite 的唯一索引拒绝，这里逐行 try/catch 跳过并计入 <paramref name="failedRowCount"/>，
        /// 其余行照常写入（不会整批回滚）。
        /// </para>
        /// </summary>
        /// <param name="drawingNo">図番（PDF 文件名去扩展名）。</param>
        /// <param name="updates">要更新的行（原 / 新部品コード 与定位键）。</param>
        /// <param name="failedRowCount">因唯一索引冲突等原因没写成功的行数。</param>
        /// <returns>实际更新的行数。</returns>
        public int UpdatePartCodes(string drawingNo, IList<PartCodeUpdate> updates, out int failedRowCount)
        {
            failedRowCount = 0;

            if (string.IsNullOrWhiteSpace(drawingNo) || updates == null || updates.Count == 0)
            {
                return 0;
            }

            string key = drawingNo.Trim();
            int updated = 0;

            string sql =
                "UPDATE [" + TableName + "] SET [" + PartCodeColumnName + "] = @新部品コード " +
                "WHERE [図番] = @図番 AND [页码] = @页码 AND [番号] = @番号 AND [" +
                PartCodeColumnName + "] = @旧部品コード;";

            using (SQLiteTransaction transaction = _connection.BeginTransaction())
            {
                using (SQLiteCommand command = new SQLiteCommand(sql, _connection, transaction))
                {
                    command.Parameters.Add(new SQLiteParameter("@新部品コード"));
                    command.Parameters.Add(new SQLiteParameter("@図番"));
                    command.Parameters.Add(new SQLiteParameter("@页码"));
                    command.Parameters.Add(new SQLiteParameter("@番号"));
                    command.Parameters.Add(new SQLiteParameter("@旧部品コード"));

                    foreach (PartCodeUpdate update in updates)
                    {
                        if (update == null ||
                            string.Equals(update.OldPartCode, update.NewPartCode, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        command.Parameters["@新部品コード"].Value = update.NewPartCode;
                        command.Parameters["@図番"].Value = key;
                        command.Parameters["@页码"].Value = update.Page;
                        command.Parameters["@番号"].Value = update.Number;
                        command.Parameters["@旧部品コード"].Value = update.OldPartCode ?? string.Empty;

                        try
                        {
                            updated += command.ExecuteNonQuery();
                        }
                        catch (SQLiteException)
                        {
                            // 换完和同図番 / 同页码 / 同番号 的另一行撞键：跳过这一行，其它行继续
                            failedRowCount++;
                        }
                    }
                }

                transaction.Commit();
            }

            return updated;
        }

        /// <summary>
        /// 读取指定図番已经登录的全部部品基本信息（按页码、番号排序）。
        /// </summary>
        /// <param name="drawingNo">図番（PDF 文件名去扩展名）。</param>
        public IList<PartBasicInfo> Query(string drawingNo)
        {
            List<PartBasicInfo> parts = new List<PartBasicInfo>();

            string sql =
                "SELECT " + JoinColumnNames() + " FROM [" + TableName + "] WHERE [図番] = @図番 " +
                "ORDER BY [页码], [番号];";

            using (SQLiteCommand command = new SQLiteCommand(sql, _connection))
            {
                command.Parameters.Add(new SQLiteParameter("@図番", (drawingNo ?? string.Empty).Trim()));

                using (SQLiteDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        PartBasicInfo part = new PartBasicInfo(
                            ReadText(reader, "図番"),
                            ReadInt32(reader, "页码"),
                            ReadInt32(reader, "番号"),
                            ReadText(reader, "部品名"),
                            ReadText(reader, "部品図番"),
                            ReadText(reader, "区分"),
                            ReadText(reader, "数量"),
                            ReadText(reader, "基本寸法"),
                            ReadText(reader, "切断寸法"),
                            ReadText(reader, "部品コード"));

                        // 部材名：库里已经是置换后的值（置换只在分析自动取得时做一次；画面保存不置换），
                        // 这里原样读入 —— 走 MemberName 的 setter 会再置换一次，链式规则（A→B、B→C）会被换两次。
                        part.SetMemberNameFromStore(ReadText(reader, "部材名"));
                        part.MemberNameAiSuggestion = ReadText(reader, MemberNameAiColumnName);
                        part.HeightMin = ReadText(reader, "H下限");
                        part.HeightMax = ReadText(reader, "H上限");
                        part.WidthMin = ReadText(reader, "W下限");
                        part.WidthMax = ReadText(reader, "W上限");
                        part.UsageKind = ReadText(reader, "使い分け");
                        part.SpecialNote = ReadText(reader, "特注");
                        part.Mitokomi = ReadText(reader, MitokomiColumnName);
                        part.CutFormula = ReadText(reader, CutFormulaColumnName);
                        part.VerifyStatus = ReadText(reader, "校验状态");
                        part.Remark = ReadText(reader, "备注");
                        part.SourceKind = ReadText(reader, "数据来源");
                        part.SourceTag = ReadText(reader, "参照元");
                        part.SourceFile = ReadText(reader, "来源表格文件");
                        part.PdfFile = ReadText(reader, "来源PDF");
                        part.LoginTime = ReadText(reader, "登录时间");

                        parts.Add(part);
                    }
                }
            }

            return parts;
        }

        /// <summary>从 PDF 路径解析図番（文件名去扩展名，与 AI 分析登录时一致）。</summary>
        public static string ResolveDrawingNo(string pdfFilePath)
        {
            return string.IsNullOrWhiteSpace(pdfFilePath)
                ? string.Empty
                : Path.GetFileNameWithoutExtension(pdfFilePath.Trim());
        }

        /// <summary>
        /// 求「参照元」要写进去的值：図番（= PDF 文件名去扩展名）的<b>前 10 位</b>。
        /// <para>
        /// 文件名常写成「図番 + 図面タイトル」（<c>H453U10001アセンブリ図.pdf</c>、
        /// <c>H467U10006_V片引戸 枠 …要領図（Ａ､Ｍ部）.PDF</c>、<c>H467U10001_…_clean.pdf</c>），
        /// 図番 本身固定 10 位（<see cref="ReferenceTagLength"/>），后面的标题 / <c>_clean</c> 都不算。
        /// 不足 10 位时原样返回（例如本来就只有 <c>H310U10004</c>）。
        /// </para>
        /// </summary>
        /// <param name="drawingNo">図番（PDF 文件名去扩展名，可带标题；null / 空白返回空串）。</param>
        public static string ResolveReferenceTag(string drawingNo)
        {
            if (string.IsNullOrWhiteSpace(drawingNo))
            {
                return string.Empty;
            }

            string trimmed = drawingNo.Trim();

            return trimmed.Length <= ReferenceTagLength
                ? trimmed
                : trimmed.Substring(0, ReferenceTagLength);
        }

        /// <summary>SELECT 的列清单（= <see cref="ColumnNames"/> 的全部列，顺序相同）。</summary>
        private static string JoinColumnNames()
        {
            StringBuilder builder = new StringBuilder();

            for (int index = 0; index < ColumnNames.Length; index++)
            {
                if (index > 0)
                {
                    builder.Append(", ");
                }

                builder.Append('[').Append(ColumnNames[index]).Append(']');
            }

            return builder.ToString();
        }

        /// <summary>按列名读取可空文本列（NULL 视为空字符串；数字 / 其它类型一律转成文本）。</summary>
        private static string ReadText(SQLiteDataReader reader, string columnName)
        {
            object value = reader.GetValue(reader.GetOrdinal(columnName));

            return value == null || value == DBNull.Value
                ? string.Empty
                : Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        /// <summary>按列名读取整数列（NULL / 空串 / 非数字一律视为 0）。</summary>
        private static int ReadInt32(SQLiteDataReader reader, string columnName)
        {
            object value = reader.GetValue(reader.GetOrdinal(columnName));
            string text = value == null || value == DBNull.Value
                ? string.Empty
                : Convert.ToString(value, CultureInfo.InvariantCulture);
            int number;

            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number)
                ? number
                : 0;
        }

        public void Dispose()
        {
            if (_connection != null)
            {
                if (_connection.State == System.Data.ConnectionState.Open)
                {
                    _connection.Close();
                }

                _connection.Dispose();
            }
        }
    }
}
