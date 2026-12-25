# AI 分析 功能说明（2026-11 改版：只剩特注品数量设定）

> **⚠ 2026-11 变更：部材名 AI 推荐机能已删除。**
> 主界面【AI 分析】按钮现在**只做特注品记录的数量设定**（见第 18 章，代码 `Services\SpecialProductQuantityAdvisor.cs`）：
> 不再调用 AI 判断部材名，不再写「部材名AI推荐」列，部品基本信息画面也不再表示这一列
> （`Services\MemberNameAiAdvisor.cs` / `Services\MemberNamePromptStore.cs` / `Prompts\MemberNameAdvisor.Prompt.txt` 已删除）。
> **第 1 ~ 17 章是删除前的历史存档**（描述的是「部材名 AI 推荐」），仅作追溯用，不要按它理解现在的行为。

> 所属项目：`MSIFAITOOLS`（.NET Framework 4.8 / WinForms / x64）
> 源文件（现行）：`Form1.cs`（`BtnAiAnalyze_Click`）、`Services\SpecialProductQuantityAdvisor.cs`、
> `Services\SpecialProductQuantityPromptStore.cs`、`Services\ChatCompletionClient.cs`、
> `Services\AiApiOptions.cs`、`Services\PartBasicInfoRepository.cs`
> 提示词（现行）：`Prompts\SpecialProductQuantityAdvisor.Prompt.txt`
> 主程序：`MSIFAITOOLS\bin\Debug\MSIFAITOOLS.exe`
> 更新日期：2026-11-16

---

## 0. 现行行为（一句话）

点【AI 分析】→ 只看 PDF 文件夹下文件名第 5 位是 `Z` 的特注品 Excel → 读整表原文交给 AI 判「数量」→
写进部品基本信息表的「数量」列与 `classify\特注品.json` 的「員数」。详见 **第 18 章**。

---

## 1. 一句话概要（历史：部材名 AI 推荐）

主界面上的绿色按钮 **【AI 分析】** 就是「**部材名 AI 推荐**」：

> 遍历【分类结果】里每个「アッセンブリ図」的 PDF，把该図番里
> **「数据来源 = `CMD分析・アッセンブリ図`」的全部行**交给 AI，
> 让 AI 结合**圈号坐标、零件图文字坐标、部材マスタ（部品 → 部材 对照）**判断
> 「这个番号的部品装在哪个部材上」，
> 结果**只写进「部材名AI推荐」列**，**不覆盖「部材名」、不改其它任何列、不新增行**。

### 1.1 为什么需要这一列

【CMD 分析】第 1 步是「按番号找圈号 → 把圈号所在零件图的全部文字用 `|` 连起来」当部材名，
有三类先天问题：

| # | 问题 | 结果 |
|---|------|------|
| ① | 两个番号（如 1 和 3）离得很近、又落进同一张零件图，代码分不清谁是谁 | 只能两个都挂上 → `鴨居\|上レール` |
| ② | 图上的文字不一定是部材名（`部品ｾｯﾄ` / `取説` / `鬼目ﾅｯﾄ` 是**部品**） | 部材名被写成部品名 |
| ③ | 图纸上根本没写部材名（只写部品名或尺寸） | 部材名为空 → 写库时补成「その他」 |

AI 分析就是来修这三类错的：结果放**推荐列**，由人在【部品信息】画面确认，避免直接改坏「部材名」。

> **旧功能已停用**：早期版本的【AI 分析】是「用 AI 从 `plu_table.txt` 提取整张部品表」
> （`PartAnalysisService.AnalyzeAndSave`），该按钮现在**不再调用**它；
> 现在按钮只做部材名判定（`MemberNameAiAdvisor`）。

---

## 2. 在工具中的位置（调用关系）

```
Form1（主窗口）
  └─ 点【AI 分析】（btnAiAnalyze）→ BtnAiAnalyze_Click（async）
        ├─ 前置检查：正在运行 / 分类结果 / 输出目录 / 有无アッセンブリ図 / 调试过滤 / AI 密钥
        ├─ Task.Run → MemberNameAiAdvisor.AnalyzeAndSave(分类快照, 分解输出目录, 日志回调)
        │     ├─ MemberNamePromptStore.Load()                 提示词（外部文件 → 内嵌资源 → 内置默认值）
        │     ├─ MemberPartCatalogLoader.LoadFor()            部材マスタ（SQLite「部材部品」表；空时导入 CSV）
        │     ├─ foreach 図番（分类 = アッセンブリ図）:
        │     │     ├─ PartBasicInfoRepository.Query(図番)     读该図番已登录的全部行
        │     │     ├─ 筛选「数据来源 = CMD分析・アッセンブリ図」 → 按页码分组
        │     │     ├─ PartsInfoIndex.Load(parts_info.json)   圈号 / 零件图文字坐标（每页一份）
        │     │     ├─ ChatCompletionClient.Complete(...)     每页 1 次（429 / 5xx / 超时自动重试 3 次）
        │     │     └─ ApplyResponse(...)                     AI 答案 + 兜底链 → 得到每行推荐值
        │     └─ PartBasicInfoRepository.UpdateMemberNameSuggestions(図番, 变化行)  只更新「部材名AI推荐」
        ├─ Task.Run → SpecialProductQuantityAdvisor.Run(PDF 文件夹, 分解输出目录, DB, AI, 日志)  ← 追加机能
        │     ├─ 扫描文件名第 5 位是 Z 的 Excel（.xls / .xlsx / .xlsm）：ExcelSheetDumper 整表原文
        │     ├─ ChatCompletionClient.Complete(...)                每个文件 1 次（判「整份数量 / 逐条員数」）
        │     ├─ PartBasicInfoRepository.UpdateQuantityBySourceFile / UpdateQuantityByPart → DB「数量」列
        │     └─ 写 classify\特注品.json 的「員数」
        └─ 汇总 → 日志 + 状态栏 + 完成弹窗
```

| 环节 | 实现 | 说明 |
|------|------|------|
| UI 入口 | `Form1.BtnAiAnalyze_Click` | 同步做检查，分析主体放 `Task.Run` 后台线程 |
| 业务编排 | `Services\MemberNameAiAdvisor.cs` | 逐図番、逐页、调 AI、应用答案 |
| 提示词 | `Services\MemberNamePromptStore.cs` | 运行时可改的 `Prompts\MemberNameAdvisor.Prompt.txt` |
| 坐标数据 | `Services\PartsInfoIndex.cs` | 读 `parts_info.json` 的 `callouts` / `texts` |
| 部材マスタ | `Services\MemberPartCatalog.cs` + `MemberPartRepository.cs` | 「部品名 → 部材名」对照，AI 的答案范围 |
| AI 接口 | `Services\ChatCompletionClient.cs` + `AiApiOptions.cs` | OpenAI 兼容 `/chat/completions` |
| 结果落地 | `Services\PartBasicInfoRepository.cs` | SQLite「部品基本信息」表，列 `部材名AI推荐` |

---

## 3. 界面位置与点击后的界面变化

按钮：`btnAiAnalyze`，文本 **`AI 分析`**，绿色（`#2E7D32`，白字，11pt 粗体），
位于「**③  分步执行**」分组（`grpSteps`）**主按钮行的第 3 个**
（整块 ③ 只在标题栏勾选 Debug 时显示，见下方「2026-11 调整」）：

| 位置 | 控件 | 文本 | 坐标（③ 分步执行 组内） | 尺寸 |
|------|------|------|--------------|------|
| 第 1 | `btnStart` | 开始分解 | (18, 24) | 190×46 |
| 第 2 | `btnCmdAnalyze` | CMD 分析 | (214, 24) | 112×46 |
| **第 3** | **`btnAiAnalyze`** | **AI 分析** | **(332, 24)** | **118×46** |

> **2026-11 调整**：`btnStart` / `btnCmdAnalyze` / `btnAiAnalyze` 三个主按钮已从
> 「②  执行」**移到「③  分步执行」的第一行**。
> **当前行为**：**③ 分步执行 整块由标题栏「DEBUG」（`chkDebug`，中 / 日都只显示 DEBUG）控制** ——
> 不勾选（默认）时 ③ 连主按钮一起不显示，④ 运行日志 直接接在 ② 执行 下面并撑满；
> 勾选后才出现（主按钮 + 第 0 ~ 6 步）。
> 「②  执行」只留【一括执行】【打开输出目录】与进度显示（② 组高 68，按钮高度 34）：
> `btnRunAll` (18, 22) 200×34、`btnOpenOutput` (230, 22) 130×34、
> `lblProgress` (376, 20)、`progressBar` (376, 40) 460×18。
> 布局由 `Form1.ApplyStepsPanelLayout` 统一摆放（③ 显示时 ④ 贴在 ③ 下面，③ 收起时 ④ 贴 ② 下面，
> 两种情况都撑到内容区底部，不留空白）。

> `btnRunAll`（**一括执行**，深紫 `#6A1B9A` 白字 11pt 粗体）＝顺序自动执行
> 【开始分解】→【CMD 分析】→【AI 分析】：复用 `RunSplitAsync` / `RunCmdAnalysisAsync` /
> `RunAiAnalysisAsync`（中间步骤不弹「完成」框，最后统一弹一次）；
> 任何一步返回 `false`（前置检查不通过 / 异常）就停下，不再跑后面的步骤。
> 第 1 步 CadPartSplitter 零件分割失败（退出码非 0）时 `RunSplitAsync` 立即停止并返回 `SplitRunOutcome.Failed`：
> 第 2 步（本工具的 PDF 分解）与【CMD 分析】/【AI 分析】都不执行（见 `Form1.IsCadSplitFailure`）；
> 未勾选 `CadSplit` 或找不到 `CadPartSplitter.exe` 不算失败，照常执行第 2 步。
> **不再询问「是否重新分解」**：分解<b>总是重新分解</b>并覆盖现有结果；
> 现有的分解结果（寄存信息）在「PDF 文件夹」路径一输入（或点【选择】选好）就自动读取到画面，
> <b>不用等输入框失去焦点</b> ——
> 该文件夹的 xy / table / plu txt 齐全时，`TryAutoReadExistingResult` 直接调用
> `UseExistingSplitResult(folder, pdfFiles)` 还原 `_lastOutputDir` / 分类列表 / 输出目录日志
> （不弹框、不重新分解、不跑分析；之后单独点【CMD 分析】/【AI 分析】时依赖的 `_classifications`
> 与 `_lastOutputDir` 因此都可用）。触发点：`txtFolder.TextChanged`（`TxtFolder_TextChanged`
> 重启 250ms 防抖 `_autoReadDebounce`，停止输入即读；点【选择】赋值 `txtFolder.Text` 也走这里）；
> 同一文件夹只读一次（`_autoReadFolder`），重新分解成功后标记为该文件夹（结果已是最新，无需再读）。

> 第 0 ~ 6 步的分步按钮**在同一个分组「③  分步执行」（`grpSteps`）里**，
> 与主按钮一起受标题栏「**DEBUG**」（`chkDebug`，中 / 日都只显示 DEBUG）控制：
> **不勾选（默认）时整块 ③ 都不显示**（平时用 ② 的【一括执行】），勾选后才出现；
> 切换时 ④ 运行日志 自动上移 / 下移并撑满（不留空白）。
> 与【AI 分析】无关：**点分步按钮不会触发 AI 分析**。

点击之后界面上的变化：

| 时机 | 变化 |
|------|------|
| 开始 | `SetRunning(true)`：相关按钮禁用（运行中不能重复点，`_isRunning` 也会直接 return） |
| 开始 | 自动切到「**日志**」页（`tabMain.SelectedTab = tabPageLog`） |
| 开始 | 进度条归零（`Style = Continuous`，`Value = 0`） |
| 开始 | 状态文字「正在 AI 分析（部材名判定，共 N 个 PDF）...」、`lblProgress` =「AI 分析中（部材名判定）...」 |
| 结束 | `SetRunning(false)`；`lblProgress` =「AI 分析完成」 |
| 结束 | 进度条：**有写库 → 置满；一条都没写 → 回到 0**（不是按図番逐格推进） |
| 结束 | 状态显示汇总文字（有失败时红色），并弹出「AI 分析完成！」对话框 |

---

## 4. 前置条件

| # | 条件 | 用途 | 不满足时 |
|---|------|------|----------|
| 1 | 已点过【开始分解】 | 需要 `<PDF 文件夹>\AiAppData\<図番>[_P<页码>]\parts_info.json` 的坐标 | 弹窗「找不到分解输出目录，请先执行【开始分解】。」 |
| 2 | 【分类结果】里至少有 1 个「アッセンブリ図」 | 决定处理范围（只处理这一类 PDF） | 弹窗「【分类结果】中没有「アッセンブリ図」的 PDF。」 |
| 3 | 该図番已由【CMD 分析】入过库 | AI 只**改一列**，不新建行、不新建表 | 该図番日志「没有「数据来源 = CMD分析・アッセンブリ図」的行，无需 AI 分析」 |
| 4 | 已配置 AI 接口密钥 | 需要联网调用 `/chat/completions` | 弹窗提示去【AI 设置】填 ApiKey，日志/状态报「未配置 AI 密钥」，直接返回 |
| 5 | （可选）部材マスタ 有数据 | 决定 AI「可以回答的部材名」范围 | 日志警告「部材マスタ 不可用：本次只用图纸上的文字判定部材名」，仍可运行 |
| 6 | （可选）`Prompts\MemberNameAdvisor.Prompt.txt` 存在 | 判定规则可调 | 回退到内嵌资源 / 内置默认值，日志写明来源 |

> 判定范围只认「数据来源」列，**不看你正在选中哪一行**：一整批里所有アッセンブリ図 都会被处理。

---

## 5. 处理流程

### 5.1 点击后的入口检查（按顺序，任一不通过即返回）

| 顺序 | 检查 | 判定 | 表现 |
|------|------|------|------|
| 1 | 是否正在运行 | `_isRunning == true` | **静默返回**（不弹窗、不写日志） |
| 2 | 有没有分类结果 | `_classifications` 为空 | 弹窗「请先点击【开始分解】，并在【分类结果】页确认分类后再执行 AI 分析。」；状态「尚未分解，无法 AI 分析」 |
| 3 | 分解输出目录 | `_lastOutputDir` 为空或目录不存在 | 弹窗「找不到分解输出目录，请先执行【开始分解】。」+ 路径；状态「找不到分解输出目录」 |
| 4 | 有没有「アッセンブリ図」 | 快照里 `Category == PdfCategory.Assembly` 的数量为 0 | 弹窗「【分类结果】中没有「アッセンブリ図」的 PDF。…」；状态「没有「アッセンブリ図」，无需分析」 |
| 5 | （仅开发调试）单文件模式 | `PartAnalysisService.DebugSingleFileOnly == true` 时只留 `DebugSingleFileName` | 找不到该文件 → 弹窗「【调试模式】只分析「xxx.pdf」…」；状态「【调试模式】未找到 xxx.pdf」 |
| 6 | AI 密钥 | `AiApiOptions.FromConfiguration().IsConfigured == false` | 弹窗列出三种配置方式（【AI 设置】/ `App.config` 的 `AiApiKey` / 环境变量 `MSIF_AI_API_KEY`）+ 读取错误明细；状态「未配置 AI 密钥」 |

检查通过后：**把【分类结果】复制成快照**（后台线程只读快照，分析期间在界面上改分类不会影响本次运行）。

### 5.2 初始化（后台线程里，一次）

| 步骤 | 内容 |
|------|------|
| 1 | `MemberNamePromptStore.Load()` → 提示词（系统提示 + 用户模板），记 `PromptSource`（外部文件 / 内置资源 / 内置默认值） |
| 2 | `MemberPartCatalogLoader.LoadFor(输出目录)` → 部材マスタ（先读 `MSIF_MemberParts.db` 的「部材部品」表；表里没有数据时才导入一次 `部材部品\部材部品.csv`） |
| 3 | 打开部品基本信息库（`<PDF 文件夹>\AiAppData\MSIF_Parts.db`） |
| 4 | 取目标：`PartAnalysisService.SelectAssemblyTargets(快照)`（分类 = アッセンブリ図） |
| 5 | 写日志：判定范围、提示语来源、部材マスタ（路径 + 部材名/部品名 件数，或不可用警告）、数据库路径、提示词加载错误 |

### 5.3 逐図番（每个「アッセンブリ図」PDF）

| 情况 | 处理 |
|------|------|
| 図番（PDF 文件名去扩展名）解析不出来 | 日志「跳过：无法从 PDF 文件名解析出図番」，不中断 |
| 该図番在库里**没有任何** `数据来源 = CMD分析・アッセンブリ図` 的行 | 日志「（図番）：没有「数据来源 = … 」的行，无需 AI 分析」，**不调 AI** |
| 有这个来源的行 | 记「需要判定 N 行（部材名 空 a 行 / その他 b 行 / 含 `\|` c 行 / 单个名字 d 行）」，进入逐页处理 |
| 处理中抛异常（接口错误、DB 错误等） | 该図番标记失败、`FailedDrawingCount++`，日志「（図番）：AI 分析失败（原因）」，**其它図番继续** |

> 「部材名」是空 / 已经是「その他」/ 单个名字 / 含 `|` 的行**全部都要判**，
> 不再只挑含 `|` 的行（早期版本只判含 `|` 的）。

### 5.4 逐页（同一図番内按「页码」分组，每页一份 `parts_info.json`）

| 情况 | 处理 |
|------|------|
| `页码 <= 0` | 当作第 1 页 |
| 该页读不到 `parts_info.json`（或解析失败） | 跳过该页全部行；日志「第 N 页：读不到 parts_info.json，跳过 X 行（可重新执行【开始分解】生成）（路径/原因）」 |
| 该页行里的番号在 `callouts` 里**一个圈号都找不到** | 跳过该页全部行；日志「第 N 页：番号在 parts_info.json 里找不到圈号（callouts），跳过 X 行」 |
| 正常 | 拼提示词 → **调一次 AI** → 解析答案 → 逐行应用 |

`parts_info.json` 的查找顺序（与【CMD 分析】共用同一份数据）：

1. 「来源PDF」列所在目录：`<PDF 文件夹>\AiAppData\<図番>[_P<页码>]\parts_info.json`；
2. 分解输出根目录：`<输出根>\<図番>[_P<页码>]\parts_info.json`；
3. 都不存在时在上述两个根里按目录名（不区分大小写）找 `<図番>` / `<図番>_P<页码>`。

> 第 1 页目录是 `<図番>\`，第 2 页起是 `<図番>_P2\`、`<図番>_P3\`…

### 5.5 调 AI（每页 1 次）

`ChatCompletionClient.Complete(系统提示词, 用户提示词)`：

| 项 | 值 |
|----|----|
| 协议 | OpenAI 兼容 `POST {BaseUrl}/chat/completions`（`Authorization: Bearer <ApiKey>`） |
| Cloudflare（`AiProvider=cloudflare`） | **端点按令牌类型自动选**：`cfut_` 令牌 → 网关统一入口 `POST https://gateway.ai.cloudflare.com/v1/<账号>/<网关>`（`cf-aig-authorization: Bearer cfut_…`，请求体是「步骤数组」）；普通 Cloudflare API 令牌（Account › Workers AI › Read）→ `POST https://api.cloudflare.com/client/v4/accounts/<账号>/ai/v1/chat/completions`（`Authorization` + `cf-aig-gateway-id: <网关 ID>`）。只有 AI Gateway 权限的令牌打账号级端点会返回 401 / 10000 |
| 超时 | `AiTimeoutSeconds`（默认 **180 秒**） |
| 自动重试 | **最多 3 次**，仅对「超时 / 网络错误 / 429 / 5xx」，间隔 2s、4s |
| 其它错误（4xx 等） | 不重试，直接抛出 → 该図番失败 |
| 调用计数 | `AiCallCount++` 只统计**成功完成**的页（重试不另计） |

### 5.6 应用答案（`ApplyResponse`）

1. 解析 AI 回应的 JSON（`{"1":"上ﾚｰﾙ","5":"その他"}`；也容忍包一层数组的写法）；
2. 逐行（同一番号的多行各自处理）按第 7 节的**兜底链**得到最终值；
3. 有值 → 写进内存对象的 `MemberNameAiSuggestion`，日志「第 N 页 番号 X：旧值 → 新值」；
4. 全页处理完后，把该図番有变化的行**一次性**写库：
   `UPDATE 部品基本信息 SET 部材名AI推荐 = ? WHERE 図番 = ? AND 页码 = ? AND 番号 = ? AND 部品コード = ?`
   （单事务；日志「（図番）：已写入「部材名AI推荐」X 行」）。

---

## 6. 送给 AI 的提示词结构

提示词文件 `Prompts\MemberNameAdvisor.Prompt.txt`，用 `[system]` / `[user]` 分节，
第一个分节之前的 `#` 注释行**不送给 AI**。用户模板里的占位符由程序替换：

| 占位符 | 内容 | 上限 / 说明 |
|--------|------|-------------|
| `{{DRAWING_NO}}` | 図番 | — |
| `{{PAGE}}` | 页码 | — |
| `{{MEMBER_TABLE}}` | 部材マスタ：可回答的部材名 一览 + 每个部材下属的部品名 | 每个部材最多列 **16** 个部品名，超出用「…」 |
| `{{CALLOUT_TABLE}}` | 圈号（番号）坐标表：番号 / 零件图 index / x / y / 是否本次要判定 | 最多 **120** 行 |
| `{{TEXT_TABLE}}` | 零件图文字坐标表：零件图 index / 文字 / 类别 / x / y（类别 = 部材名候选 / 位置标记 / 其它） | 最多 **240** 行 |
| `{{DISTANCE_TABLE}}` | 程序算好的「番号 → 候选部材名」距离表 + 程序建议分配 | 同一候选名只保留最近一处 |
| `{{TARGET_TABLE}}` | 待判定行：番号 / 现在的部材名 / 图上候选部材名 / 部材マスタ线索 | 同一番号多行只列一次 |

坐标单位是 mm，原点在图面左上角（x 向右、y 向下）。
**只送「待判定番号所在零件图」的数据，但同一张零件图上其它番号的坐标也一起给**，
AI 才能比较远近、判断「哪个番号贴哪个部材名」。

AI 的回答被要求「只输出一个 JSON 对象，key = 番号，value = 部材名或『その他』」。

---

## 7. 判定与兜底链（最关键的一节）

每一行的推荐值按下面顺序取值，**AI 只是第一顺位，不是唯一顺位**：

| 顺位 | 来源 | 条件 | 日志 |
|------|------|------|------|
| ① | **AI 的答案** | 先过 `MatchCandidate` 白名单：<br>a. 该番号在图纸上的候选文字 → 用**图上的写法**；<br>b. 部材マスタ 的**部材名**（含「その他」）→ 用**マスタ 的写法**（图上可能根本没印）；<br>c. 部材マスタ 的**部品名** → 换成它所属的部材名；<br>d. 都对不上 → **丢弃**（防 AI 编造） | 被丢弃：「第 N 页 番号 X：AI 给出的「…」既不在图上候选里、也不在部材マスタ里，已丢弃」 |
| ② | **坐标距离覆盖 AI**（`PreferNearest`） | 仅当①的答案来自「图上候选」，且程序算出的「最近候选」与它不同、且最近比次近**近 ≥ 10%**（`ConfidentGapRatio`） | 「第 N 页 番号 X：AI 判为「A」，但「B」在坐标上近 34%，按距离判定」 |
| ③ | **程序距离建议**（`BuildDistanceAssignments`） | AI 没给 / 给了但被丢弃：按同一零件图内「圈号 → 候选文字」距离升序分配，**同番号只取第一个、同一处文字只配一个番号** | 「第 N 页 番号 X：AI 未给出，按坐标距离判定 → B」 |
| ④ | **候选唯一** | 该番号图上候选去重后**只有 1 个** → 直接用它 | 无（静默） |
| ⑤ | **部材マスタ 反推现在的部材名** | 现在的部材名本身就是部材名 → 原样；是部品名 → 换成它所属的部材名；マスタ 里没有 → 空 | 「第 N 页 番号 X：AI 未给出，按部材マスタ判定 → 右縦枠」 |
| ⑥ | **跳过** | 以上都不行 → 不写推荐（保留该行旧的推荐值） | 只计入「跳过 N 行」 |

补充规则：

- **文字归一化比较**：NFKC（半角カナ → 全角カナ、全角英数 → 半角）+ 去掉全部空白 + 统一大写。
  所以 CSV 里的 `上ﾚｰﾙ` 与 AI 回的 `上レール`、图上的 `上レール` 都能对上。
- **答案范围**：只能是「该番号图纸候选」或「部材マスタ 的部材名」，否则一律丢弃。
- **判断不出部材**时统一用 `その他`（`PartBasicInfo.MemberNameFallback`）。
- **「その他」也是有效答案**：会写进推荐列（不会因为等于「その他」被当成没判）。
- **同一行多次点击**：每点一次都重新算、重新覆盖推荐列（不是追加历史）。

---

## 8. 写库规则

`PartBasicInfoRepository.UpdateMemberNameSuggestions(図番, 变化行)`：

| 项 | 值 |
|----|----|
| 表 | `部品基本信息`（`<PDF 文件夹>\AiAppData\MSIF_Parts.db`） |
| 写的列 | **只有** `部材名AI推荐`（`MemberNameAiColumnName`） |
| 定位键 | `図番` + `页码` + `番号` + `部品コード`（与唯一索引 `ux_部品基本信息_図番_页码_番号_部品コード` 一致） |
| 不动的列 | `部材名`、`登录时间`、`校验状态`、`参照元`、`数据来源` …… |
| 空值 | 推荐值为空的行**跳过**（不会清空已有推荐） |
| 事务 | 一个図番一个事务，一次提交 |
| 返回值 | 实际 `UPDATE` 行数；若某行的 `部品コード` 期间被别人改过 → 该行 0 行更新（日志的「写库 N 行」可能小于「AI 推荐 N 行」） |

> 因为**不动「部材名」**，所以 AI 结果只是「建议」：需要人在
> 【分类结果】选中 PDF 行 →【部品信息】画面看 `部材名AI推荐` 列，确认后再决定是否采用。

---

## 9. 日志与结果

### 9.1 开始时写入的日志（颜色随级别）

| # | 文本 |
|---|------|
| 1 | `==================================================` |
| 2 | `AI 分析开始（部材名判定）：N 个「アッセンブリ図」PDF` |
| 3 | `AI 配置：接口 <BaseUrl>，模型 <Model>，密钥 <前 4 位>****<后 4 位>（来源：环境变量 / AI 设置画面 / App.config / 内置默认值）` |
| 4 | `分解输出目录：<…\AiAppData>` |
| 5 | `只处理「数据来源 = CMD分析・アッセンブリ図」的行（部材名 为空 / その他 / 含 \| 都要判），参照「部材部品\部材部品.csv」→ 结果写进「部材名AI推荐」列` |
| 6 | `部品基本信息数据库：<…\MSIF_Parts.db>` |
| 7 | `【调试模式】只分析指定文件：xxx.pdf`（仅调试开关打开时） |

> 第 5 行沿用 CSV 的说法；**实际运行时优先读 `MSIF_MemberParts.db` 的「部材部品」表**，
> `部材部品\部材部品.csv` 只在数据库为空时导入一次。

### 9.2 逐図番 / 逐页 / 逐行

| 级别 | 文本 |
|------|------|
| Info | `部材名AI推荐：处理「数据来源 = CMD分析・アッセンブリ図」的全部行（…）→ 结果写进「部材名AI推荐」列` |
| Info | `AI 提示语：<外部文件 / 内置资源 / 内置默认值>` |
| Info | `部材マスタ：<路径>（部材名 X 件 / 部品名 Y 件）` |
| Warning | `部材マスタ 不可用：本次只用图纸上的文字判定部材名（…数据库里还没有数据，也没读到 部材部品\部材部品.csv）` |
| Info | `部品基本信息数据库：<路径>` |
| Warning | `  跳过：无法从 PDF 文件名解析出図番` |
| Info | `  <図番>：需要判定 N 行（部材名 空 a 行 / その他 b 行 / 含 \| c 行 / 单个名字 d 行）` |
| Warning | `    第 N 页：读不到 parts_info.json，跳过 X 行（可重新执行【开始分解】生成）（路径/原因）` |
| Warning | `    第 N 页：番号在 parts_info.json 里找不到圈号（callouts），跳过 X 行` |
| Warning | `    第 N 页：AI 未给出可用的 JSON（回应：…前 200 字…），改为按坐标距离 / 候选唯一判定` |
| Warning | `    第 N 页 番号 X：AI 给出的「…」既不在图上候选里、也不在部材マスタ里，已丢弃` |
| Warning | `    第 N 页 番号 X：AI 判为「A」，但「B」在坐标上近 N%，按距离判定` |
| Info | `    第 N 页 番号 X：AI 未给出，按坐标距离判定 → B` / `… 按部材マスタ判定 → B` |
| Info | `    第 N 页 番号 X：（空） → 上ﾚｰﾙ` |
| Success | `    <図番>：已写入「部材名AI推荐」X 行` |
| Error | `  <図番>：AI 分析失败（原因）` |

### 9.3 汇总文字（状态栏 / 日志 / 完成弹窗同一份）

`MemberNameAiAdvisor.BuildSummaryText`：

```
部材名 AI 推荐完成：目标図番 12 个，有待判定行的図番 10 个，需要判定 240 行，
AI 推荐 196 行，写库 196 行，跳过 44 行，调用 AI 15 次，
部材マスタ 部材名 18 件 / 部品名 96 件
```

- 部材マスタ 没读到时换成「部材マスタ 未找到（只用图纸文字）」；
- 有失败时追加「，失败 N 个図番」；
- 有推荐 → 绿色，0 推荐 → 橙色；有失败 → 状态栏红色。
- 完成弹窗：「AI 分析完成！」+ 上面这段 + 数据库路径 + 「可在【分类结果】选中 PDF 行后点击【部品信息】，查看「部材名AI推荐」列。」

### 9.4 示例（一段完整日志）

```
==================================================
AI 分析开始（部材名判定）：12 个「アッセンブリ図」PDF
AI 配置：接口 https://…/v2，模型 deepseek-v4.1-flash-1017，密钥 abcd****wxyz（来源：AI 设置画面）
分解输出目录：D:\work\pdf\AiAppData
只处理「数据来源 = CMD分析・アッセンブリ図」的行（部材名 为空 / その他 / 含 | 都要判），参照「部材部品\部材部品.csv」→ 结果写进「部材名AI推荐」列
部品基本信息数据库：D:\work\pdf\AiAppData\MSIF_Parts.db
部材マスタ：D:\MSIFDB\MSIF_MemberParts.db（部材名 18 件 / 部品名 96 件）
H310-三方枠：需要判定 23 行（部材名 空 0 行 / その他 5 行 / 含 | 3 行 / 单个名字 15 行）
    第 1 页 番号 1：（空） → 上ﾚｰﾙ
    第 1 页 番号 3：鴨居|上レール → 上枠
    第 2 页 番号 7：AI 判为「鴨居」，但「上枠」在坐标上近 34%，按距离判定
    H310-三方枠：已写入「部材名AI推荐」21 行
--------------------------------------------------
部材名 AI 推荐完成：目标図番 12 个，有待判定行的図番 10 个，需要判定 240 行，AI 推荐 196 行，写库 196 行，跳过 44 行，调用 AI 15 次，部材マスタ 部材名 18 件 / 部品名 96 件
部品基本信息数据库：D:\work\pdf\AiAppData\MSIF_Parts.db
```

---

## 10. 配置项

### 10.1 AI 接口（`AiApiOptions`）

取值优先级：**环境变量 → 【AI 设置】画面保存的用户配置 → `App.config` → 内置默认值**。

| 项 | 环境变量 | App.config | 默认值 |
|----|----------|------------|--------|
| 调用方式 | `MSIF_AI_PROVIDER` | `AiProvider` | `api`（可写 `cloudflare` / `claude-cli`） |
| 密钥 | `MSIF_AI_API_KEY` | `AiApiKey` | （空 → **接口地址 = 该提供方的内置地址时自动用内置密钥**：ModelArts → `AiApiOptions.DefaultApiKey`，Cloudflare → `CloudflareDefaultApiToken`（`cfut_…`）；换成别的地址则为空，按钮直接拒绝运行） |
| 接口地址 | `MSIF_AI_BASE_URL` | `AiBaseUrl` | `https://api-ap-southeast-1.modelarts-maas.com/v2`（`AiProvider=cloudflare` 时默认 `https://api.cloudflare.com/client/v4/accounts/<账号>/ai/v1`） |
| 模型 | `MSIF_AI_MODEL` | `AiModel` | `deepseek-v4.1-flash-1017`（`AiProvider=cloudflare` 时默认 `workers-ai/@cf/deepseek-ai/deepseek-v4.1-flash-1017`） |
| Cloudflare 网关 ID | `MSIF_AI_GATEWAY_ID` | `AiGatewayId` | `lixil-living-bom-extract-ai-gateway`（只在 `AiProvider=cloudflare` 且接口地址是内置 Cloudflare 地址时；留空 = 不加 `cf-aig-gateway-id`，走 default 网关） |
| 超时（秒） | `MSIF_AI_TIMEOUT_SECONDS` | `AiTimeoutSeconds` | `180` |

**Cloudflare 选项**（`AiProvider=cloudflare`，【AI 设置】里的第 2 个「调用方式」）：
Cloudflare 有**两套端点、两套认证头**，`AiApiOptions` 的构造函数按密钥类型自动选（`ChatCompletionClient.SendOnce` 按域名配头）：

| 密钥 | 端点 | 认证头 | 请求体 | 模型写法 |
|------|------|--------|--------|----------|
| **`cfut_` 开头**（AI Gateway 的 Authenticated Gateway 令牌，**只有 AI Gateway 权限**） | `POST https://gateway.ai.cloudflare.com/v1/<账号>/<网关>`（网关统一入口 Universal endpoint） | `cf-aig-authorization: Bearer cfut_…`（**不发** `cf-aig-gateway-id`，网关已经在路径里） | 「步骤数组」：`[{"provider":"compat","endpoint":"chat/completions","headers":{"content-type":"application/json"},"query":{…OpenAI 聊天请求体…}}]` | `workers-ai/@cf/deepseek-ai/…` |
| 普通 Cloudflare API 令牌（**Account › Workers AI · Read** 权限） | `POST https://api.cloudflare.com/client/v4/accounts/<账号>/ai/v1/chat/completions` | `Authorization: Bearer …` + `cf-aig-gateway-id: <网关 ID>` | OpenAI 聊天请求体 | `@cf/deepseek-ai/…` |

- 为什么网关走「步骤数组」：这是 `ai-gateway-provider`（`createAiGateway({ accountId, gateway, apiKey })` +
  `createUnified()`）实测可用的请求写法；网关内部再把它转成
  `…/v1/<账号>/<网关>/compat/chat/completions` 发给 Workers AI。见
  `ChatCompletionClient.BuildRequestBody` / `AiApiOptions.IsCloudflareGatewayUniversal`。
- 为什么必须分流：官方文档写明 `/accounts/{account_id}/ai/*` 端点需要 Workers AI 权限，
  **“A token that holds only an AI Gateway permission returns 401 with error code 10000”** ——
  也就是 `cfut_` 令牌打账号级 REST 一定 401。所以密钥是 `cfut_` 开头、地址又是 `…/ai/v1` 时，
  请求地址会自动改写成网关统一入口（【AI 设置】里的输入不用改；状态行 /【测试连接】显示的是实际地址）。
- 已在地址里写网关域名（`https://gateway.ai.cloudflare.com/v1/<账号>/<网关>`，带 `/compat`、
  `/compat/chat/completions` 也行）时统一整理成不带尾巴的统一入口地址。
- 接口地址允许直接粘资料里的 `https://api.cloudflare.com/client/v4/accounts/<账号>/ai/run`，
  `AiApiOptions.NormalizeCloudflareBaseUrl` 会整理成 `…/ai/v1`。
- 模型名也会按端点自动整理：`api.cloudflare.com/…/ai/v1` 用 `@cf/deepseek-ai/…`，
  网关地址用 `workers-ai/@cf/deepseek-ai/…`（`ChatCompletionClient.NormalizeModelForEndpoint`）。
- 注意：网关请求的 `Content-Type` 只能是 `application/json`，**不能带 `charset=utf-8`** ——
  带了网关会返回 `502 / 2006 The provider did not return a valid response`（已实测复现；
  正文仍是 UTF-8 字节，不需要声明 charset）。
- 前提：走网关时，该网关在 Cloudflare 控制台把 **Workers AI Billing** 设为 **Unified billing**（统一计费）——
  没设的话 Workers AI 会返回 `2044 / provider credentials required` 之类的错误，日志里能看到原文。
- 401 时 `ChatCompletionClient.BuildCloudflareAuthHint` 会追加排查提示
  （令牌要出自该网关的 Settings → Create authentication token / 网关 ID 与令牌所属网关一致 / 账号 ID 一致）。

**内置测试密钥兜底**（`AiApiOptions.TryApplyBuiltInApiKey`）：凡是从上面三级都读不到密钥 **且** 接口地址（去末尾 `/`、忽略大小写后）正好是 `https://api-ap-southeast-1.modelarts-maas.com/v2`，就用 `DefaultApiKey`（ModelArts 试用期的测试 Key）。`AiProvider=cloudflare` 时同理：地址正好是内置的 Cloudflare 地址就用 `CloudflareDefaultApiToken`（`cfut_…`）。目的是：发布包被 `Publish-Signed.ps1 -SecretMode` 清空 `AiApiKey` 之后，AI 分析仍然能用。【AI 设置】画面的状态行会显示「密钥未配置，已自动使用内置测试密钥 / 内置 Cloudflare 令牌」。把接口地址改成 OpenAI 官方 / DeepSeek / 本地 Ollama 之类，这些内置密钥就不会带出去。


**串台的内置密钥**（`AiApiOptions.IsForeignBuiltInApiKey`）：调用方式选 Cloudflare 但密钥还是内置的 ModelArts 测试 Key（`DefaultApiKey`），或反过来 —— 多半是切换调用方式时密钥框旧值没被替换就保存了。
- 这种密钥打到当前端点必然 401（Cloudflare 会返回 `401 / 10000 Authentication error`），所以**一律当「没填」处理**：`TryApplyBuiltInApiKey` 里先清空再走内置密钥兜底（只在该提供方的内置地址下兜底），构造函数里 Cloudflare 模式则直接换成内置 `cfut_` 令牌（受 `IsBuiltInKeyAllowed` 开关约束）。
- **反方向不会自动补 ModelArts 测试 Key**（避免把内置 Key 带到用户自填的第三方地址上）：云端接口模式拿到 `cfut_` 令牌且地址不是内置地址时视为未配置。
- 【AI 设置】里切换调用方式时会把内置 ModelArts 测试 Key 换成内置 `cfut_` 令牌；保存 / 测试前 `BuildSettings` 也会拦下串台的内置密钥并提示。

【AI 设置】画面的配置写在 `%APPDATA%\MSIFAITOOLS\ai-settings.json`，**保存后立即生效**，不必重启。

### 10.2 部品基本信息数据库

| 优先级 | 位置 |
|--------|------|
| ① | `App.config` 的 `PartDatabasePath`（绝对路径 = 固定该文件；相对路径 = 相对 `AiAppData`） |
| ② | `<PDF 文件夹>\AiAppData\MSIF_Parts.db`（默认，跟着项目走） |
| ③ | `<程序目录>\Data\MSIF_Parts.db`（还没有分解输出目录时的兜底；新位置没库时会自动从旧位置复制一次） |

### 10.3 部材マスタ

| 数据 | 优先级 |
|------|--------|
| 数据库文件 | `MSIF_MEMBER_PARTS_DB` → `App.config` 的 `MemberPartDatabasePath` → `D:\MSIFDB\MSIF_MemberParts.db` → `<程序目录>\Data\MSIF_MemberParts.db`（D 盘不可用时） |
| 首次导入用的 CSV | `MSIF_MEMBER_PARTS` → `App.config` 的 `MemberPartDataPath` → 从分解输出目录逐级向上找 `部材部品` 文件夹 → 从程序目录逐级向上找；优先 `部材部品.csv`，没有时用最新的 `部材部品*.csv` |

> 数据库里**表 `部材部品` 有数据就不会再读 CSV**。要重新导入：清空该表或删掉 `MSIF_MemberParts.db`。

### 10.4 提示词

| 优先级 | 来源 |
|--------|------|
| ① | `<程序目录>\Prompts\MemberNameAdvisor.Prompt.txt`（**运行时可改，改完下次点击立即生效**，按修改时间自动重载） |
| ② | 编译进 exe 的同名内嵌资源（`MSIFAITOOLS.Prompts.MemberNameAdvisor.Prompt.txt`） |
| ③ | 内置默认值（前两者都不可用时） |

实际用了哪一份，日志里的「AI 提示语：…」会写出来。

---

## 11. 涉及的数据文件

| 文件 / 库 | 位置 | 谁生成 | 本功能 |
|-----------|------|--------|--------|
| `parts_info.json` | `<PDF 文件夹>\AiAppData\<図番>[_P<页码>]\` | 【开始分解】 | **只读**（圈号 + 零件图文字坐标） |
| `MSIF_Parts.db`（表 `部品基本信息`） | `<PDF 文件夹>\AiAppData\` | 【CMD 分析】/【部品信息】 | **读行 + 只更新 `部材名AI推荐`** |
| `MSIF_MemberParts.db`（表 `部材部品`） | `D:\MSIFDB\`（可配置） | 首次由 CSV 导入；【部品信息】保存时追加 | 只读（首次导入时写表） |
| `部材部品\部材部品.csv` | 程序目录 / 项目目录（可配置） | 人工维护 | 只读（只在数据库为空时导入一次） |
| `Prompts\MemberNameAdvisor.Prompt.txt` | 程序目录 | 人工维护 | 每次运行读取 |
| `%APPDATA%\MSIFAITOOLS\ai-settings.json` | 用户目录 | 【AI 设置】画面 | 读取接口配置 |

本功能**不写** PDF、不写 `AiAppData` 里的其它文件、不建新表。

---

## 12. 错误处理与健壮性

| 场景 | 表现 |
|------|------|
| 运行中重复点击 | 直接忽略（无提示、无日志） |
| 未分解 / 无分类结果 | 弹窗 + 状态提示，不进入分析 |
| 没有「アッセンブリ図」 | 弹窗 + 状态提示，不进入分析（后台 `AnalyzeAndSave` 也有同样的兜底判断：目标为 0 时只写一条警告日志就返回） |
| 未配置密钥 | 弹窗列出三种配置方式 + 读取错误明细，日志/状态报「未配置 AI 密钥」 |
| `parts_info.json` 缺失 / 损坏 | **只跳过该页**，其它页继续，日志写明原因与路径 |
| 该页番号找不到圈号 | **只跳过该页**（省一次 AI 调用） |
| AI 返回非法 JSON / 不带 JSON | 不整页放弃：日志警告 + 改用「坐标距离 / 候选唯一」兜底 |
| AI 编造候选外的文字 | 该行答案丢弃，走兜底链；日志写明被丢弃的文字 |
| AI 判错但坐标明显更近（≥10%） | 改用距离最近者，日志写明两者与百分比（保证同数据每次结果一致） |
| 接口 401 / 403 / 其它 4xx | 不重试，该図番失败，其它図番继续 |
| 接口 429 / 5xx / 超时 / 网络错误 | 自动重试 3 次（2s、4s），仍失败 → 该図番失败，其它図番继续 |
| 单个図番抛异常 | 记「AI 分析失败（原因）」、`FailedDrawingCount++`，不中断整批 |
| 数据库打不开 / 写库异常 | 该図番失败（`UPDATE` 在单事务里，失败不会写半截） |
| 部材マスタ 不可用 | 警告日志，退化为「只用图纸文字」，仍会跑完 |
| 提示词文件读不到 | 静默回退到内嵌资源 / 内置默认值，日志写明来源（有加载错误时追加警告） |
| 分析期间在界面上改分类 | 本次运行不受影响（用的是开始时的快照） |

---

## 13. 性能与 AI 调用次数

| 项 | 值 |
|----|----|
| 每页调用次数 | **1 次**（仅当该页至少有 1 个番号能在 `callouts` 里找到圈号） |
| 不调 AI 的情况 | 図番没有待判行 / 该页读不到 `parts_info.json` / 该页番号一个圈号都没有 |
| 一次任务的总次数 | 约等于「各図番的页数」之和（例：12 个図番 × 平均 1.3 页 ≈ 15 次，与日志「调用 AI 15 次」一致） |
| 单次最长耗时 | 超时 180 秒 ×（1 次 + 2 次重试）≈ 最坏 9 分钟/页 |
| 界面响应 | 分析主体在 `Task.Run` 后台线程；主界面不卡，但按钮已禁用防重复 |
| 写库 | 每个図番 1 个事务，行数与「待判定行数」同量级 |
| 内存 | 逐页读 `parts_info.json`，不整批缓存所有 PDF 的坐标 |

---

## 14. 已知限制与注意事项

1. **只判一种来源**：只处理「数据来源 = `CMD分析・アッセンブリ図`」的行；`CMD分析・要領図` /
   `CMD分析・特注品.json` / `AI分析` / `手工追加` 的行不判（需要时在【部品信息】里手工改）。
2. **不改「部材名」**：推荐列只是建议，最终采用需要人工确认；两个列可能长期不一致。
3. **重跑会覆盖**：每次点击都重新计算并覆盖 `部材名AI推荐`，不保留历史、不做变更记录。
4. **部材マスタ 决定上限**：マスタ 为空 / 不全时，AI 只能从图纸文字里选，
   「图上只写部品名」的情况基本判不出来，效果明显变差。
5. **AI 答案必须在白名单内**：候选外的文字一律丢弃 → 可能出现较多「跳过 N 行」。
6. **提示词有截断**：每页最多送 240 条文字、120 条圈号、每个部材 16 个部品名；
   圈号 / 文字特别多的复杂图可能信息不全。
7. **同番号多行**：待判定表里同一番号只列一次（省 token），但该番号的每一行都会写推荐，
   所以同番号不同 `部品コード` 的行会拿到同一个推荐值。
8. **进度条不逐格推进**：开始归零、结束时有写库就置满，不表示「第几个図番」。
9. **必须联网**：接口整図番失败后没有「完全本地重算」的路径（只有坐标距离 / 候选唯一 / 部材マスタ 兜底）。
10. **`页码 <= 0` 按第 1 页处理**：若某行的页码是 0（数据来自其它工具/手工），可能配到第 1 页的 `parts_info.json`。
11. **分类范围来自本次运行**：处理哪些 PDF 取决于当前【分类结果】（来自 `PdfInfoList.txt`）；
    改了分类需要重新分解 / 刷新后再点。
12. **调试开关**：`PartAnalysisService.DebugSingleFileOnly` / `DebugSingleFileName` 只用于开发自测，正式使用请保持 `false`。
13. **需要先跑【CMD 分析】**：本功能不产生部品行，只填一列；没入库就无从判定。

---

## 15. 手工测试清单

| # | 步骤 | 期望 |
|---|------|------|
| 1 | 把【AI 设置】里的 ApiKey 清空（并确认 `App.config` 的 `AiApiKey`、环境变量 `MSIF_AI_API_KEY` 也都为空）后点【AI 分析】 | 弹窗提示三种配置方式；日志/状态「未配置 AI 密钥」；不发起任何请求 |
| 2 | 不分解直接点【AI 分析】 | 弹窗「请先点击【开始分解】…」；状态「尚未分解，无法 AI 分析」 |
| 3 | 分解 +【CMD 分析】后点【AI 分析】 | 自动切日志页；依次出现 9.1 的 6 行日志；结束时日志出现汇总行 + 完成弹窗 |
| 4 | 日志逐図番检查 | 「需要判定 N 行（部材名 空…/その他…/含 \|…/单个名字…）」四段加起来 = N |
| 5 | 打开【部品信息】看 `部材名AI推荐` 列 | 有推荐值；**`部材名` 列完全没变**；其它列（登录时间等）没变 |
| 6 | 对比日志「AI 推荐 N 行」与「写库 N 行」 | 一般相等；若 `部品コード` 期间被改过会略小 |
| 7 | 把某一页的 `<図番>_P2` 目录临时改名后重跑 | 日志「第 2 页：读不到 parts_info.json，跳过 X 行（…）」；第 1 页仍正常 |
| 8 | （开发自测）把 `PartAnalysisService.DebugSingleFileOnly` 指向某个図番、并删除该図番的全部部品行后点【AI 分析】 | 日志「没有「数据来源 = … 」的行，无需 AI 分析」；`调用 AI` 次数不增加 |
| 9 | 运行中点其它按钮 | 按钮为禁用状态；重复点【AI 分析】无反应（`_isRunning`） |
| 10 | 改 `Prompts\MemberNameAdvisor.Prompt.txt` 一句话后重跑 | 无需重编译即生效（日志「AI 提示语：外部文件」） |
| 11 | 在既没有 `D:\MSIFDB\MSIF_MemberParts.db`、也找不到 `部材部品\部材部品.csv` 的环境跑（或把 `MemberPartDatabasePath`、`MemberPartDataPath` 都指向不存在的路径） | 日志「部材マスタ 不可用：本次只用图纸上的文字…」；任务仍能跑完 |
| 12 | 断网后重跑 | 重试 3 次后该図番「AI 分析失败（…请求超时/网络错误…）」，其它図番继续，汇总里「失败 N 个図番」 |

---

## 16. 变更记录

| 日期 | 内容 |
|------|------|
| 2026-12-08 | **内置测试密钥可关闭（合规）**：新增开关 `App.config` → `AiUseBuiltInTestKey`（默认 `true`，保持原行为）。写成 `false`（或环境变量 `MSIF_AI_ALLOW_BUILT_IN_KEY=false`）时，`AiApiOptions.TryApplyBuiltInApiKey` 不再兜底，密钥为空就真的提示「未配置 AI 密钥」。发布脚本对应参数：`-NoBuiltInKey`（把包内 `exe.config` 写成 `false`，并在「发布信息.txt」留一行记录）。对外分发（客户 / 演示 / 公司外）一律带上，理由见 `docs\许可与合规_检查清单.md` 2.1。 |
| 2026-11-25 | **AI 密钥不再"丢"**：`Publish-Signed.ps1` 默认会清空发布包 `exe.config` 的 `AiApiKey`，导致打开程序后【AI 设置】里密钥是空的。新增内置测试密钥兜底 `AiApiOptions.DefaultApiKey`（ModelArts 试用期测试 Key）：只有「密钥为空」且「接口地址 = `DefaultBaseUrl`（`.../modelarts-maas.com/v2`）」时才生效，换地址 / 用本机 Claude Code 时不受影响；`AiApiOptions.IsBuiltInApiKey` 供日志（`Describe()` 追加「内置测试密钥」）和【AI 设置】状态行提示。 |
| 2026-11-18 | **默认 AI 连接换新**：接口地址 `https://api-ap-southeast-1.modelarts-maas.com/v1` → `.../v2`，模型 `deepseek-v4-flash` → `deepseek-v4.1-flash-1017`（密钥不变）。改动位置：`App.config`（`AiBaseUrl` / `AiModel`）、`Services\AiApiOptions.DefaultBaseUrl` / `DefaultModel`、`AiSettingsForm.ModelPresets`（新模型排在第一位）；[AI 设置] 画面的端点预设 / 模型下拉随之更新。 |
| 2026-11-16 | **删除部材名 AI 推荐**：【AI 分析】只保留特注品记录的数量设定；删除 `MemberNameAiAdvisor` / `MemberNamePromptStore` / `Prompts\MemberNameAdvisor.Prompt.txt`，部品基本信息画面去掉「部材名AI推荐」列（数据库列保留作历史残留，保存时原值透传）。本文第 1 ~ 17 章转为历史存档。 |
| 2026-11-15 | 初版：按当前代码整理「AI 分析 = 部材名 AI 推荐」的完整行为（前置条件、逐図番/逐页流程、提示词 7 张表、6 级兜底链、写库规则、日志文案、配置项、手工测试清单）。 |
| （历史） | 判定范围从「只判部材名含 `\|` 的行」扩大到「数据来源 = `CMD分析・アッセンブリ図` 的全部行」；提示词新增「部材マスタ」表、「距离表」与「程序建议分配」，并加入 AI 与坐标距离冲突时的覆盖规则。 |
| （历史） | 旧的「用 AI 从 `plu_table.txt` 提取整张部品表」功能停用，按钮改为只做部材名判定（`MemberNameAiAdvisor`）。 |

---

## 17. 相关文档

- `docs\CMD分析_步骤命名.md`：CMD 分析第 0 ~ 6 步的命名与顺序（第 1 步就是部材名 `|` 的来源）。
- `PdfPreviewForm_功能说明.md`：PDF 预览窗口（核对图纸时用）。
- 提示词原文：`MSIFAITOOLS\Prompts\MemberNameAdvisor.Prompt.txt`（文件头注释里也写了判定顺序）。

---

## 18. 追加机能：特注品记录的数量设定（2026-11-15）

> 这是现在【AI 分析】**唯一**的处理内容。
> （2026-11-16 前另一个批次是「部材名判定」，该机能已删除，本文件第 1 ~ 17 章仅作历史存档。）
> 数量设定失败只写日志，不影响其它步骤。

### 18.1 做什么

对选择的 PDF 文件夹下**文件名第 5 位是 `Z`**（特注品，判定口径 = `CmdSpecialProductRule`）的
Excel（`.xls` / `.xlsx` / `.xlsm`）判断数量，并写到：

| 写入目标 | 具体位置 | 定位方式 |
|----------|----------|----------|
| 部品基本信息表 | 「数量」列（`QuantityColumnName`） | 「来源表格文件 = 该図番的 `AiAppData\<図番>\特注品.csv`」（= 【CMD 分析】第 4 步登录的行） |
| `classify\特注品.json` | 每条明细的「員数」 | `file` 相同的条目 |
| `特注品.csv` | **不写** | 该文件由【CMD 分析】最前面一步重新生成，手改会被覆盖 |

### 18.2 两种典型写法（提示词里写死的判定规则）

| 情形 | 例子 | 结果 |
|------|------|------|
| 文章型 | `I400Z10006.xls` 正文 / 注記 写着「1個追加(同梱)」 | `fileQuantity = 1` → 该文件全部行的「数量」= 1（有「同梱」没写数字也按 1） |
| 表型 | `I400Z10002.xls` 的 sheet1 表格里有 数量 / 員数 / 個数 / 入数 / QTY 列 | 逐条 `items[].員数` → 按 部品コード / 部品名 对上行的「数量」 |

两种都有时**表型优先**；数量只照抄 Excel 原文（全角数字、`A` / `C` / `G` 类型代号都不换算、不合计）。

### 18.3 处理流程（一个文件）

1. `ExcelSheetDumper.Read` → 整表原文（所有工作表 + 行号 + 单元格原文 + 矩形 / 文本框里的文字，最多 3 万字符）；
2. 从 `特注品.json` 取该 `file` 的已有条目（品種 / 部品名 / 部品コード）作对照；
3. `ChatCompletionClient.Complete` → 解析 `{"fileQuantity", "source", "reason", "items":[…]}`；
4. `UpdateTzJson`：`fileQuantity` 先写该文件全部条目，逐条 `items` 再覆盖；
5. `UpdateDatabase`：`UpdateQuantityBySourceFile`（整份）→ `UpdateQuantityByPart`（逐条，部品コード OR 部品名）。

### 18.4 安全约定

- 数据库文件不存在（还没做过【CMD 分析】）时**不新建库**，只写 `特注品.json`，日志「数据库还不存在…」；
- 判不到数量 / AI 解析失败：该文件不动任何数据，其它文件继续；
- 只改「数量」与「員数」两处，其它列（部材名 / 部品名 / 备注 / 登录时间…）不动；
- 【CMD 分析】第 4 步现在也会把 `特注品.csv` 的「員数」写进「数量」列，
  所以重跑【CMD 分析】后想保留 AI 判的数量，**再点一次【AI 分析】**即可。

### 18.5 日志长什么样

```text
特注品数量设定：扫描 <PDF 文件夹> 下的 Excel（文件名第 5 位是 Z = 特注品）→ AI 判数量 → 写部品基本信息「数量」列 + 特注品.json 的「員数」
  提示语：外部文件（…\Prompts\SpecialProductQuantityAdvisor.Prompt.txt）
  I400Z10006.xls：整份 1（依据：文章）→ DB 数量 3 行 / 特注品.json 3 条
  I400Z10002.xls：逐条 4 条（依据：表）→ DB 数量 4 行 / 特注品.json 0 条
  特注品数量设定：扫描 6 个 Excel（特注品 2 个），AI 调用 2 次 → 写数据库 7 行 / 特注品.json 的「員数」3 条（整份 1 个 / 逐条 4 条 / 没读到数量 0 个 / 跳过 0 个）
```

数字对不上时先看「提示：」行（`特注品.json` 里没有该文件 / 数据库里没有对应的行 等）。

### 18.6 常见问题

| 现象 | 原因 / 处理 |
|------|-------------|
| 日志「读不到 Excel 文字」 | 该 `.xls` 是扫描图 / 加密文件；把文件另存成 `.xlsx` 再试 |
| 日志「数据库里没有对应的行」 | 该図番还没做过【CMD 分析】第 4 步，或该図番的部品品種没命中清单 `PdfInfoList.txt` 的「品種」列 |
| 数量写成空 | AI 没在文件里找到数量（提示行会带 AI 的说明） |
| 表型的数量对不上部品 | AI 给的 品種 / 部品名 / 部品コード 与 `特注品.json` 不一致；改提示词让 AI 以「已登记的部品」为准 |

