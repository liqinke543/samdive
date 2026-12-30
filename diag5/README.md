# diag5 隔离取证

只创建 dev/windows-v1-launch-diag5。唯一父 a9ac69f3038964509d3ba53a3f6ec68b65a38977。它相对 328118778dada2ad168fcf15d572f95a39892a6b 仅改工作流。工作流钉住 pins.sha256，清单核本目录其余文件。用 git show 提取 diag3 除工作流外的原始文件，避免 Windows 换行转换。依次核 01 后 control、变体后各树清单、门禁前像、sdk-pri-gate.patch 后 11 件及各树清单。所有补丁和清单均为原始字节，原有钉值零修改。02、03、04 互斥。旧 lab 脚本保留，禁止调用。原有应用、项目、依赖、测试与 ci.ps1 仓库文件未改。

每个矩阵作业使用独立的 Windows x64 运行器。按顺序执行 audit、路径归一的 mutate、restart_model、布局与映射合成测试、CLI 反例、Build.Tests、Package.Tests、原 ci.ps1 的同目录观察副本。观察副本保留所有原断言、失败即停和测试顺序，仅为外部命令记码、记 SDK 位置和异常行，给应用发布增加被动快照 targets 和诊断日志。build.ps1 只由合成测试模拟，绝不触发实际签包。允许 ci.ps1 在 runner 本地生成一次未签名中间件执行原 pack、unpack、身份、摘要、无签名检查。作业结束随 runner 销毁。无签名、证书、安装、激活或发布操作。

## 失败隔离

- 不使用 GITHUB_ENV 或 GITHUB_OUTPUT。在同一步内直接传变量。按 ci.ps1 的 build/run-* 唯一目录定位 package、check、feed、nuget、locked 和 Samdive.msix。绝不挑第一份。自检核对 ci 路径、插桩锚点、XML、Csc 选择、嵌套原包、证书格式与退出码隔离。
- PowerShell 每次外部调用后立即保存 LASTEXITCODE，Python 每个子进程单独保存 returncode。报告 exits 为门禁结果，commands 按执行顺序列出 ci 内各命令和码。ciFailureLine 是观察副本里异常被捕获的位置。编译诊断码单列。缺记录不能推断通过。CI 自身中止后仍尽可能取证。裸日志、绝对路径、源码、证书内容、包体和 XML 均不上传。
- fail-fast 关闭。首步写 checkout 占位，阶段失败标明 phase，运行中持续保存，always 只上传本树 report.json。平台强杀或附件服务故障不能保证回收。旧门禁失败、关键证据缺失均保留失败。resourceGate 真实执行 --inputs，故意没有批准文件及参考，只有 2 是预期未验。另行核编译输入、页面、载荷、布局和摘要，2 不能抵消任何失败。绿色仅表示取证流程完成，绝不批准签包。

## 解读

- 只读本次应用发布的 MSBuild 诊断日志，以唯一目标 Samdive.dll 的 WinExe Csc 调用提取全部显式 .cs 实参，核其输出与发布程序集一致，事后逐件散列并运行 generated_entry。出现响应文件、缺命令、多命令或歧义均不认。它不能证明构建期间没有并发改写。
- 同一发布目标执行前记录 before 或明确 absent，完成后复核快照与 stage，解包后再转储。未完成时 stage 可能仍是原图。03 记录发布日志中 PRI 代码、相关消息指纹及警告和冲突行数，计数可能包含重复日志和其他 SDK 警告。04 对同相对键逐级比较唯一直接层级、候选（含限定符和内容），按键摘要报告不同、缺失、无法解析与额外目标键。未取得独立预定映射，不能把探索性相等当作批准。失败前没有解包则单列发布端初查。
- App 实际锁定图逐包记录 resolved、contentHash、实际两个还原目录元数据与 feed 字节一致性、官方来源、原包摘要、验签退出和证书指纹。原包直接或一层 MSIX/AppX 成员列出相对路径，所有架构匹配项都列，不挑第一项。需另行核定 x64 来源路径、签名者和保护清单。首轮在线生成锁、二轮离线锁定还原，不替代独立审批。仅回报脱敏摘要。
- 云端仍须核 pwsh、VS、SDK 10、Csc 实际日志格式、NuGet 签名与缓存、MakePri detailed 结构和合并记录、04 键路径与限定符、四个附件。此流程不验证真机启动，也不证明故障已修复。
