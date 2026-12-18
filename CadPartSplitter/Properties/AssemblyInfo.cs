using System.Reflection;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("CadPartSplitter")]
[assembly: AssemblyDescription("CAD 工程图纸自动零件识别与分割工具")]
// 公司名 / 版权不能留空：留空时 exe 的「文件属性 → 详细信息」看起来就像来历不明的野包，
// SmartScreen 与安全软件对这类文件的评分更差（见 docs\病毒误报_对策.md 第 1 章第 2 项）。
// 取值与主程序 Properties\AssemblyInfo.cs 保持一致；若要改成公司正式名称，
// 两个工程 + 代码签名证书的主体（Subject）必须同时改（见 docs\许可与合规_检查清单.md 2.4）。
[assembly: AssemblyCompany("MSIF")]
[assembly: AssemblyProduct("CadPartSplitter")]
[assembly: AssemblyCopyright("Copyright © 2026 MSIF")]
[assembly: ComVisible(false)]
// 每次对外发版请递增版本号：客户 / 安全软件看到「版本号永远 1.0.0.0、文件哈希却每次都变」的 exe，
// 更容易按可疑程序处理，而且同一版本的误报加白结果无法沿用到新文件（hash 变了要重新提交）。
// 1.0.1.0：补 app.manifest（asInvoker / supportedOS / longPathAware）、批量对话框列出失败原因
[assembly: AssemblyVersion("1.0.1.0")]
[assembly: AssemblyFileVersion("1.0.1.0")]
