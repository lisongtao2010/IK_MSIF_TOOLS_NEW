# 主画面 · 悬浮「AI 机器人」图标 功能说明

> 一个蓝色圆形的小机器人图标，**一直浮在所有窗口的最前端**；
> **单击**它就把主画面还原并放到最前，**按住**可以拖到屏幕任意位置，
> **右键**弹出菜单「打开 AI 对话面板（当前文件夹）」/「退出程序」。
> 实现：`AiRobotButtonForm.cs`（无 Designer，界面代码自绘）+ `AiChatForm.cs`（AI 对话窗口），
> 由 `Program.Main` 在主画面显示之前创建。

---

## 1. 作用

| 场景 | 效果 |
| --- | --- |
| 主画面被别的程序挡住（Excel / PDF 阅读器 / 浏览器……） | 图标仍然浮在最前面，点一下主画面就回到最前 |
| 主画面最小化（任务栏上找不到 / 被一堆窗口压住） | 点图标 = 还原（最大化状态下被最小化的仍还原成最大化）并置前 |
| 主画面在另一块屏幕 | 图标跟着主画面所在的屏幕摆（首次）；点一下把那块屏幕的主画面置前 |
| 想换位置 | 按住图标拖到任意位置；松手后停在那里（本次运行内保留） |
| 正在表格里编辑单元格 | 点图标后焦点交给主画面（编辑中的单元格会先提交），输入内容不会丢 |
| 想就当前文件夹问 AI | **右键**图标 →「打开 AI 对话面板（当前文件夹）」：以主画面当前选择的文件夹为对话对象，做多轮 AI 对话（见第 3.1 节） |
| 想结束程序 | **右键**图标 →「退出程序」：关闭主画面（程序结束，图标 / PDF 预览 / 部品信息画面一起关闭） |
| 关闭主画面 | 图标一起关闭（不占任务栏、不进 Alt+Tab）；打开的 AI 对话面板也一起关闭 |

**它不做**：不触发分解 / 分析（对话只读文件夹，不写任何文件）。

---

## 2. 外观

- 无边框的**圆形窗口**（`Region` 裁成圆形，圆形以外根本不是窗口，桌面上看不到方块底色）。
- 蓝色渐变底 + 白色外圈；中间是白色机器人头（天线 + 黄色小灯 + 两只眼睛 + 一条嘴）。
- 全部**代码自绘**（`OnPaint` / `DrawRobot`），没有图片资源；坐标按窗口边长比例算，
  换 DPI / 换尺寸时整只机器人等比缩放。
- 悬停：底色 / 外圈变亮（`_hover`）；按下：底色变深并整体下移一点（`_pressed`），有「按下去」的手感。
- 尺寸：96 DPI 下 58 像素（`BaseSize`），150% 缩放 = 87 像素；首次位置在屏幕工作区右下角，
  距右 / 下边各 24 像素（`DefaultMargin`，按 DPI 缩放）。

---

## 3. 操作

| 操作 | 结果 |
| --- | --- |
| 左键单击 | 主画面还原（最小化时）+ `Activate` + `BringToFront` + `SetForegroundWindow` |
| 按住左键移动超过 4 像素（`DragThreshold`，按 DPI 缩放） | 拖动图标；松手后若在屏幕外自动收进工作区（避开任务栏） |
| 按住左键只抖了一下（&lt; 4 像素） | 松手仍算单击 |
| 鼠标悬停 | 图标变亮 + 显示提示（中日双语，跟随界面语言） |
| **右键单击** | 弹出菜单：「打开 AI 对话面板（当前文件夹）」/「退出程序」（文字随界面语言，见下） |
| 菜单「打开 AI 对话面板（当前文件夹）」 | 以主画面当前选择的文件夹为对话对象打开 `AiChatForm`（单实例）；没选文件夹 / 文件夹不存在时先把主画面弹到最前并弹提示 |
| 菜单「退出程序」 | 先把主画面弹到最前，再关掉主画面 = 结束程序；部品信息画面有未保存的修改时先询问（见下） |
| Alt+F4 / 试图关闭图标 | 忽略（`OnFormClosing` 取消 `CloseReason.UserClosing`），图标要「一直在」 |
| 关闭主画面 | 主画面 `FormClosed` → 图标跟着 `Close()` |

提示文字（`UpdateToolTipText`）：

- 中文：「AI 机器人：单击把主画面放到最前（按住可拖到别处；右键可打开 AI 对话面板 / 退出程序）」
- 日本語：「AI ロボット：クリックでメイン画面を最前面へ（押したままドラッグで移動できます。右クリックで AI 会話パネルを開く / アプリを終了）」

「退出程序」时若【部品信息】画面有未保存的修改（`PartBasicInfoForm.ConfirmBeforeExit`）：

| 选择 | 结果 |
| --- | --- |
| 是 | 保存后退出程序（保存失败 / 校验不通过 = 不退出，留在当前画面） |
| 否 | 放弃修改并退出程序（未保存标记一起清掉，主画面关闭时不会再问一次） |
| 取消 | 不退出，留在当前画面（主画面保持打开） |

---

## 3.1 AI 对话面板（右键 →「打开 AI 对话面板（当前文件夹）」）

窗口：`AiChatForm.cs`（纯代码界面，无 Designer）；文件夹内容快照：`Services\AiChatFolderContextBuilder.cs`；
多轮发送：`Services\ChatCompletionClient.cs` 的 `Complete(systemPrompt, IList<ChatCompletionMessage>)`。

| 项目 | 做法 / 说明 |
| --- | --- |
| 对话对象 | 主画面当前选择的文件夹（`Form1.SelectedFolderPath` = 主画面「PDF 文件夹」输入框的路径）。每次发送前重新读取，不缓存 |
| 没选文件夹 / 不存在 | 不打开窗口：先把主画面弹到最前，再弹提示（请先选择文件夹 / 文件夹不存在或无法访问：路径） |
| 读取范围 | 第一层文件（不递归）+ 第一层子文件夹名；若存在 `AiAppData`（或当前文件夹本身就是 `AiAppData`），再**递归读取其中的解析结果**。只读，不写、不创建任何文件 |
| AiAppData 自动利用 | `AiAppData` 是【开始分解】/ CMD 分析已经生成的 PDF / Excel 解析结果目录。检测到时，`plu_table.txt`、`tables\table_NN.csv`、`01_基本図_部品機能情報.csv` / `01_アッセンブリ図_部品機能情報.csv`、`02_要領図_部品機能情報.csv`、`parts_info.json`、`xy.txt`、`classify\PdfInfoList.txt`、`特注品.csv / json` 等会按优先级摘录进提示词；**已有对应解析结果的 PDF / Excel 原文不再重复摘录**（清单仍列出），避免重复占用上下文 |
| AiAppData 清单 / 摘录上限 | 文件目录最多列 300 个（`MaxAiAppDataListedFiles`）；内容最多摘录 32 个文件、合计 35000 字（`MaxAiAppDataExcerptFiles` / `MaxAiAppDataContentChars`），单文件最多 8000 字、同一子文件夹最多 16 个文件（`MaxAiAppDataCharsPerFile` / `MaxAiAppDataFilesPerFolder`）。问题里出现某个図番时，该图番的文件排在最前；`MSIF_Parts.db` 只列文件名，不展开二进制内容 |
| 文件清单 | 最多列前 300 个第一层文件（`MaxListedFiles`），含文件名 / 大小 / 修改时间；超出时提示其余未列出 |
| 内容摘录 | 文本类（.txt / .csv / .tsv / .md / .json / .xml / .ini / .log / .yaml / .html / .sql / .cs / .py / .ps1 / .bat 等）读开头；PDF 读前 3 页（`MaxPdfPages`）；Excel 读第一个工作表前 40 行 × 30 列（`MaxExcelRows` / `MaxExcelColumns`） |
| 摘录上限 | 第一层文件单个最多 6000 字、合计最多 30000 字（`MaxCharsPerFile` / `MaxContentChars`）；有 `AiAppData` 关键解析结果时第一层合计最多 12000 字（`MaxContentCharsWithAiAppData`），优先把预算留给解析结果；超出部分截断并在对话里提示 |
| 多轮对话 | 保留最近 12 条 / 合计 24000 字以内的历史一起发给 AI（`MaxHistoryMessages` / `MaxHistoryTotalChars`），按用户 + AI 成对丢弃旧消息，避免以 AI 消息开头 |
| AI 调用 | 沿用【AI 设置】（`AiApiOptions.FromConfiguration()`）；窗口内【AI 设置】按钮直接打开 `AiSettingsForm`；未配置时提示先配置 |
| 单实例 | 已打开时再点菜单只把窗口提到最前并刷新当前文件夹（`ShowPanel` / `FindOpenInstance`），不会开第二个 |
| 跟着主画面切换文件夹 | 窗口激活（`OnActivated`）、点【刷新文件夹】、发送前都会重新同步；路径变化时在对话里追加一条提示 |
| 窗口关闭 | 主画面关闭时一起关闭；AI 还在回答时关窗口先确认一次 |
| 输入 / 操作 | 输入框 `Ctrl+Enter` 发送；【发送】【清空对话】（确认后清空并重写欢迎说明）【刷新文件夹】【AI 设置】；回答中所有按钮与输入框置灰 |
| 中日双语 | 窗口标题 / 按钮 / 标签由 `UiLocalization.Attach` 自动切换（日语条目在 `Services\UiText.Japanese.cs`）；弹窗 / 状态 / 对话内提示用 `UiText.P(中, 日)`；窗口打开中切换语言时标题 / 按钮 / 标签 / 状态栏立即刷新（已经输出的对话记录保留当时的文字） |

日本語表示（主要文字）：

| 中文 | 日本語 |
| --- | --- |
| 打开 AI 对话面板（当前文件夹） | AI 会話パネルを開く（現在のフォルダー） |
| AI 对话（当前文件夹） | AI 会話（現在のフォルダー） |
| 刷新文件夹 / 发送 / 清空对话 / AI 设置 | フォルダーを更新 / 送信 / 会話をクリア / AI 設定 |
| 请先在主画面选择要对话的文件夹（PDF 文件夹）。 | 先にメイン画面で会話対象のフォルダー（PDF フォルダー）を選択してください。 |
| 当前选择的文件夹不存在或无法访问：… | 選択中のフォルダーが存在しないか、アクセスできません：… |

---

## 4. 实现要点

| 项目 | 做法 / 理由 |
| --- | --- |
| 一直在最前端 | `TopMost = true`（= `WS_EX_TOPMOST`） |
| 不占任务栏 / 不进 Alt+Tab | `CreateParams.ExStyle |= WS_EX_TOOLWINDOW`（`0x00000080`） |
| 不抢焦点 | `ShowWithoutActivation = true`：程序启动时图标自己冒出来，不从主画面抢焦点；单击时焦点直接交给主画面。**不加** `WS_EX_NOACTIVATE` —— 该样式让窗口无法激活，而 Windows 只允许前台窗口 `SetCapture`，拖动一出图标范围就会断 |
| 拖动 | `OnMouseDown` 里 `Capture = true`（否则鼠标一离开 58 像素的小圆就收不到 `MouseMove`）；松手时无论在哪都 `Capture = false` 并按住位置恢复悬停状态 |
| 单击置前 | 最小化先 `ShowWindowAsync(SW_RESTORE)`（最大化状态被最小化的仍还原成最大化，不用 `WindowState = Normal`）；再 `Activate` / `BringToFront` / `SetForegroundWindow` |
| 前台锁兜底 | `SetForegroundWindow` 返回 `false` 时短暂 `TopMost = true; TopMost = false`（只闪一下，且有兜底保证能用） |
| 圆形外观 | `UpdateWindowRegion()`：`Region = new Region(圆形路径)`；窗口尺寸 / DPI 变化时重算（`OnResize` / `OnDpiChanged`） |
| 自绘与缩放 | `OnPaint` + `DrawRobot(graphics, unit, offsetY)`：所有坐标按 `unit`（窗口边长）的比例算；按下时 `offsetY` 下移 |
| 高 DPI | `AutoScaleMode.None` + `DeviceDpi / 96` 手动算尺寸；`OnDpiChanged`（PerMonitorV2）时重算并收进新屏幕 |
| 生命周期 | `Program.Main`：`new Form1()` → `new AiRobotButtonForm(mainForm)` → `Show()` → `Application.Run(mainForm)`；`finally` 里 `Dispose`；主画面 `FormClosed` 时图标自己也 `Close()` |
| 右键菜单 | `ContextMenuStrip = _contextMenu`（`InitializeContextMenu`）：「打开 AI 对话面板（当前文件夹）」+ 分隔线 +「退出程序」（`ShowImageMargin = false`）；`Opening` 事件里刷新文字；`OnMouseDown` 只处理左键，右键由 `ContextMenuStrip` 弹出 |
| 打开 AI 对话面板 | `MenuChat_Click`：取 `Form1.SelectedFolderPath` → 空 / 目录不存在时 `BringMainWindowToFront()` + `MessageBox` 提示 → 否则 `AiChatForm.ShowPanel(main)` |
| 退出程序 | `MenuExit_Click` → `ExitApplication`：① `BringMainWindowToFront()`（确认框不会被别的窗口挡住）→ ② 已打开部品信息画面时调 `PartBasicInfoForm.ConfirmBeforeExit()`（「取消」直接 return，不退出）→ ③ `_mainForm.Close()`（`Application.Run` 结束、图标随主画面 `FormClosed` 关闭）；主画面已不在 / 关闭出错时 `Application.Exit()` 兜底 |
| 未保存确认（部品信息） | `PartBasicInfoForm.ConfirmBeforeExit()`：`dgvParts.EndEdit()` → `ConfirmUnsavedChanges("退出程序")` → 选「否」时 `SetDirty(false)`，主画面 `FormClosed` 再关本画面时（`OnFormClosing`）不会重复询问 |
| 创建失败 | `Program.Main` 用 `try/catch` 包住：图标只是快捷入口，创建失败不影响主画面启动 |
| 中日双语 | 提示文字 / 菜单文字走 `UiText.P(中, 日)`；`UiText.LanguageChanged` 时刷新（图标本身不显示文字）；「退出程序」的未保存确认整句在 `Services\UiText.Japanese.cs` 里有对应日语条目；对话窗口的固定控件文字同样在 `Services\UiText.Japanese.cs` 里登记 |

---

## 5. 日本語表示

| 中文 | 日本語 |
| --- | --- |
| AI 机器人（窗口标题） | AI ロボット |
| AI 机器人：单击把主画面放到最前（按住可拖到别处；右键可打开 AI 对话面板 / 退出程序） | AI ロボット：クリックでメイン画面を最前面へ（押したままドラッグで移動できます。右クリックで AI 会話パネルを開く / アプリを終了） |
| 打开 AI 对话面板（当前文件夹）（右键菜单） | AI 会話パネルを開く（現在のフォルダー） |
| 退出程序（右键菜单） | アプリを終了 |
| 有未保存的修改。…是否先保存，再退出程序？… | 未保存の変更があります。…先に保存してからアプリを終了しますか？… |

---

## 6. 留意 / 排查

| 现象 | 原因 / 处理 |
| --- | --- |
| 图标不见了 | 只随主画面存在：主画面关闭后图标也关闭；重新启动程序即恢复 |
| 点了主画面没到最前 | 极端情况下被系统前台锁挡住：再点一次，或点任务栏的主画面按钮（图标会用 `TopMost` 兜底） |
| 图标挡住主画面右下角的按钮 | 按住拖到别处即可；首次位置固定在工作区右下角，不改设置 |
| 图标比预想的大 / 小 | 尺寸按 DPI 缩放（96 DPI 下 58 像素）；调 `BaseSize` 即可 |
| 多显示器 | 首次摆在主画面所在屏幕的右下角；拖到别的显示器后按那块屏幕的 DPI 重算尺寸 / 收进工作区 |
| 图标出现在 Alt+Tab 里 | 不应出现（`WS_EX_TOOLWINDOW`）；若出现说明 `CreateParams` 的 `ExStyle` 被覆盖 |
| 右键没弹菜单 | 菜单来自 `Form.ContextMenuStrip = _contextMenu`（`InitializeContextMenu`）；`_contextMenu` 不能 dispose 掉 / 被换掉 |
| 点「退出程序」没反应（部品信息画面还在） | 部品信息画面有未保存的修改、确认框里点了「取消」→ 按设计不退出；先保存或再点一次选「否 / 是」 |
| 点「打开 AI 对话面板」提示先选文件夹 | 主画面「PDF 文件夹」为空 → 在主画面选好文件夹后再点；路径不存在时提示「当前选择的文件夹不存在或无法访问」 |
| AI 回答「无法确定」/ 看不到某个文件 | 对话读取**第一层**文件 + `AiAppData` 里的解析结果（PDF 只前 3 页、Excel 只第一个工作表前 40 行、扫描图片 PDF 无文字）；`AiAppData` 只摘录关键文件，`MSIF_Parts.db` 只列文件名；其它子文件夹需要把文件夹改选到那一层 |
| 有 `AiAppData` 但 AI 没用到 | 确认它就在当前选择的文件夹下（或直接把文件夹选到 `AiAppData`）；发送时状态栏会显示「已读取 AiAppData（N 个文件）」。问具体图纸时把図番写进问题（例如 `H310U10004 的部品表`），该图番的文件会优先摘录 |
| 在主画面换了文件夹，对话对象没变 | 切回对话窗口（激活时自动同步）或点【刷新文件夹】；发送前也会再同步一次 |
| 改了【AI 设置】没生效 | 设置只影响下一次发送：重新发送问题即可；正在回答中发送按钮是置灰的 |
