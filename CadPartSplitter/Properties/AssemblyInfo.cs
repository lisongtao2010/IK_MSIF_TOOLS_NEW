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
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
