# Preview 5 候选 0.1.3.0 未签名取证

只创建 dev/windows-v1-preview5-test5。唯一父 06aad7df083208657c8dee78b1f2228756a83952，核其相对 diag4 仅新增取证文件和修改工作流。diag4 为 a9ac69f3038964509d3ba53a3f6ec68b65a38977。它相对 328118778dada2ad168fcf15d572f95a39892a6b 仅改工作流。工作流钉住 pins.sha256，清单核本目录其余文件。用 git show 提取 diag3 除工作流外的原始文件，避免 Windows 换行转换。依次核 01 后 control、变体后各树清单、门禁前像、sdk-pri-gate.patch 后 11 件及各树清单。所有补丁和清单均为原始字节，原有钉值零修改。02、03、04 互斥。旧 lab 脚本保留，禁止调用。原有应用、项目、依赖、测试与 ci.ps1 仓库文件未改。

每个矩阵作业使用独立的 Windows x64 运行器。按顺序执行 audit、路径归一的 mutate、restart_model、布局与映射合成测试、CLI 反例、Build.Tests、Package.Tests、原 ci.ps1 的同目录观察副本。观察副本保留所有原断言、失败即停和测试顺序，在版本校验前指定上一版 0.1.2.0，按原递增逻辑打包，核发布及解包版本为 0.1.3.0。为外部命令记码、记 SDK 位置和异常行，给应用发布增加被动快照 targets 和诊断日志。build.ps1 只由合成测试模拟，绝不触发实际签包。允许 ci.ps1 在 runner 本地生成一次未签名中间件执行原 pack、unpack、身份、摘要、无签名检查。作业结束随 runner 销毁。无签名、证书、安装、激活或发布操作。

## 失败隔离

- 不使用 GITHUB_ENV，包审核输出仅供下一步使用。在同一步内直接传变量。按 ci.ps1 的 build/run-* 唯一目录定位 package、check、feed、nuget、locked 和 Samdive.msix。绝不挑第一份。自检核对 ci 路径、插桩锚点、XML、Csc 选择、嵌套原包、证书格式与退出码隔离。
- PowerShell 每次外部调用后立即保存 LASTEXITCODE，Python 每个子进程单独保存 returncode。报告 exits 为门禁结果，commands 按执行顺序列出 ci 内各命令和码。ciFailureLine 是观察副本里异常被捕获的位置。编译诊断码单列。缺记录不能推断通过。CI 自身中止后仍尽可能取证。裸日志、绝对路径、源码、证书内容和 XML 均不上传。
- fail-fast 关闭。首步写 checkout 占位，阶段失败标明 phase，运行中持续保存，always 单独上传本树 report.json。平台强杀或附件服务故障不能保证回收。旧门禁失败、关键证据缺失均保留失败。resourceGate 真实执行 --inputs，故意没有批准文件及参考，只有 2 是预期未验。另行核编译输入、页面、载荷、布局和摘要，2 不能抵消任何失败。绿色仅表示取证流程完成，不批准正式签包。

## 解读

- 只读本次应用发布的 MSBuild 诊断日志，以本次 MSBuild 报告的唯一 IntermediateAssembly 绝对路径筛选 WinExe Csc 调用，仅合并编译器参数逐项相同的重复日志（去除尾部 TaskId），提取全部显式 .cs 实参，核其输出与发布程序集一致，事后逐件散列并运行 generated_entry。出现响应文件、缺命令、多组不同参数指向最终路径或其他歧义均不认。它不能证明构建期间没有并发改写。
- 同一发布目标执行前记录 before 或明确 absent，完成后复核快照与 stage，解包后再转储。未完成时 stage 可能仍是原图。03 记录发布日志中 PRI 代码、相关消息指纹及警告和冲突行数，计数可能包含重复日志和其他 SDK 警告。04 对同相对键逐级比较唯一直接层级、候选（含限定符和内容），按键摘要报告不同、缺失、无法解析与额外目标键。未取得独立预定映射，不能把探索性相等当作批准。失败前没有解包则单列发布端初查。
- App 实际锁定图逐包记录 resolved、contentHash、实际两个还原目录元数据与 feed 字节一致性、官方来源、原包摘要、验签退出和证书指纹。原包直接或一层 MSIX/AppX 成员列出相对路径，所有架构匹配项都列，不挑第一项。需另行核定 x64 来源路径、签名者和保护清单。首轮在线生成锁、二轮离线锁定还原，不替代独立审批。仅回报脱敏摘要。
- 云端仍须核 pwsh、VS、SDK 10、Csc 实际日志格式、NuGet 签名与缓存、MakePri detailed 结构和合并记录、04 键路径与限定符、六个报告。此流程不验证真机启动，也不证明故障已修复。


保留原四树和全部既有断言。若发布前仍无主 PRI，03 仍应失败，绝不能把该作业判绿。原有 ciErrors 保留作为代码集合，新增 warningCodes、errorCodes 和缺索引报错标记。资源检查仍要求缺批准时返回 2，并额外确认页面和载荷通过后的固定输出，不能用任意 2 代替。未触达门禁时保留实际非零。

04 保留 candidate 严格指纹，另记每键解析阶段、类型、子标签、无法解码数、属性名差异及限定符、值、内容各自摘要。decodedComparable 为假时不能判断内容等价。diagnostic delta 不作为签名条件，也不生成批准映射。签名前置不变，仅测试通道另按下述条件保留未签名中间件。


## 设备测试通道

第六树 sdk 重放 01 对照全套，额外请求 AppxGeneratePriEnabled、PriIndexName 并关闭 SDK 自动签名。在原手工目标运行前捕获 PublishDir、TargetDir、IntermediateOutputPath 根部的 resources.pri。属性是否被本版本 SDK 消费未验。没有输出、不同摘要或应用图不含双页和框架候选时不出 SDK 包。SDK 包另复制已验 stage，仅替换主 PRI 后打包、解包、逐文件复核，原手工包和证据目录保持原状。sdkTrial、native 系列地图、native-resourceGate 和 testPackage 对应这条路径。原 unsignedSha256 对应手工基线。

已授权 cloud 作业选择成功的 SDK 树，缺有效 SDK 证据时选择成功的 controls 树。两树均无效则停。用 gh 只读同次运行作业结论与报告，校验 ZIP 摘要后选择。独立重编重验，要求主 PRI 摘要不变，签前只接受 publication.py 清单检查通过的包。在临时 runner 上用 7 天不可导出代码签名私钥签副本并清理。只上传一个签名测试包及其公证书、说明与清单，保留 3 天。六树与决策报告保留 7 天，明确区分矩阵未签名摘要、重编摘要与签后摘要。未安装、未验真机、未发 Release。旧资源门禁照常报告，非通过不得作为正式批准。delta 为空不证明相等，候选属性交换会丢失对应关系。相同参数的真实重编和重复日志仍不可分，后续应核 MSBuild TaskId、项目实例和编译时输入快照。

SDK 仅按自己的 nativeGateStage、解包图和独立 Controls 图直接路径检查。Microsoft.UI.Xaml 子树下与库同路径的键至少一项须在两边都能完整解码直接候选。decodedFrameworkKeys 不证明全部键等价。原门禁须在载荷核对后按预期缺批准而停，另用故意无效的清单验证拒绝位置。试验结论由下载端再对比 control 图，仅凭手工分支或返回 2 都不能认定通过。

本轮 sdk 和 controls 只用各自解包主图核可签性。独立临时目录仅放三份固定摘要的框架 PRI，按 zh-CN、Samdive.Windows.Test 用 MakePri 生成并详细转储 framework-reference。该图的 entries 给出预期框架键数，不能用上次仅合并 Controls 的 174 代替。应用图必须恰多 Files/App.xbf 和 Files/Desk.xbf 两项，去掉双页后全路径集合摘要必须相同。两图均须唯一、逐级计数完整且根下 Microsoft.UI.Xaml 唯一非空，应用图至少一个框架键能与独立 Controls 图同路径双向解码。signing_map.signable 在留件、选树和重编签前都执行。选树的 selectedMap 和重编统计必须一致。single04 仍用 04 单库，只诊断。controls 在原 04 和门禁钉值通过后叠 05-three.patch，加入另两库并同步 TRIAL 项目钉值，再核 05-three.sha256。跨树同一性仅供诊断。此门禁不替代正式逐候选一致性审查。

SDK 树显式请求 ProjectPriFileName=resources.pri，同时在覆盖前按 ProjectPriFullPath 抓取实际输出。不对外写绝对路径。sdkTrial 记录相对路径、文件名和是否发布。若发布副本实际叫 Samdive.pri，先留存到独立取证目录；所有来源须同摘要，独立打包目录统一 resources.pri，根部仍只许四个 PRI。frameworkCounts 为三库各自详细转储计数，mergedEntries 为参考合并数，sdkPathDelta 对比双页加三库，统计不代替门禁。

## test3 的留证与 SDK 调整

运行 52758215133 的 controls 原始和重编门禁通过。失败在 publication.py 旧第 16 行文件名规则，尚未进 cloud.ps1。新版本保留 failures 标签，另按 failureDetails 输出阶段、异常类型、受影响的相对路径（不适用为 null）、原因和可用的外部退出码。清点遇到多件拒绝时逐件记录并统一失败。签名失败只报阶段和类型、行号及数值，不保留私钥或原始异常文本。报告随原七日附件保留。

SDK 报告保留 sdkPathDelta。SamdiveGate.dll 是磁盘原生依赖。仅 SDK 树按 GateFile 从 Content 移除，待 SDK 生成主图后复制原生编译件到发布根，新旧包均继续核摘要。补 nativeMapError 及 nativeGateStage 分段；保留双页加三库的严格键集合。原生图未过时不得拿手工图补位。

清单保留 XML 三件包元数据、测试声明、固定 WinUI map.html、程序和元数据、PRI/XBF、PNG 及 .NET deps/runtimeconfig JSON 的限制。Xml 只在列名的 System.* 运行时程序集根路径和 Pilot 副本中例外，须具 PE DLL 和 CLI 目录。只兼容 [Content_Types].xml 的方括号编码。MUI 限 86 个实测语言目录各两种 XAML 文件名，工作负载 JSON 限根下 workloads.json 和 workloads.{365,j32,lnl,qnn,stx}.json。两类以及固定 map.html 均核本次解包摘要，报告 assetEvidence 中的 originalMatches 列出已验签且能回指的来源。原始源码、符号、密钥、证书和未知扩展仍拒绝。清点失败查看 report.json 的 inventoryTypes 和 failureDetails，或日志 REJECT。

上次 SDK 原生图名为 Samdive，未满足 check_dump 首项 PRI identity。追加请求 ProjectPriIndexName=Samdive.Windows.Test，是否被 SDK 采用以 maps.native 为准，不改身份门禁。

## test5 签后比对和链错误

cloud.ps1 通过 sign_checks.py 检查 MakeAppx 解包前后两份逐件 SHA256 表。签后只可新增 AppxSignature.p7x 和 AppxMetadata/CodeIntegrity.cat，区分大小写，签后必须有根目录 AppxSignature.p7x，CodeIntegrity.cat 可无。原有文件不豁免。signedPayload.differences 列出全部新增违规、缺失及改变路径。签名者、Publisher、证书用途和载荷仍须符合原要求。
SignTool verify /pa 的 signToolVerify 记录退出码、状态及去路径文本。仅认可成功且 Authenticode 为 Valid，或退出 1 且完整诊断仅为 CERT_E_UNTRUSTEDROOT（0x800B0109 或对应英文）。后者仍要求 Authenticode 有效或仅报告同一错误。其他错误、混合原因和未识别格式均停。绝不导入 Root。

云端待核 SignTool 的实际退出码和表头格式。非零退出只有 1 可进入单一根错误检查，2 或其他值一律停。检查 report.json 的 signToolVerify.exit、text、status、statusMessage。已识别 Index Algorithm Timestamp 表头、等号分隔线和单个 SHA256 无时间戳行，不跳过未知诊断。
