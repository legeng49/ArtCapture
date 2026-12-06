ArtCapture 更新诊断工具 · Windows 10/11 x64 · .NET Framework 4.8

1. 把 ZIP 完整解压到控制机上可写的文件夹，例如桌面。使用发生更新失败的同一 Windows 用户账号。
2. 双击 ArtCapture-UpdateDiagnostics.exe，等待完成提示。采集程序可以保持关闭。
3. 把工具旁新生成的 ArtCapture-UpdateReport-日期-时间-标识.zip 回传。可先解压检查里面的三份文本。

检测摘要包含用户模式代码完整性状态、AppLocker 有效组策略的 EXE 规则类型数量和最近相关拦截。
更新助手记录来自当前用户的 ArtCapture\Updates，区分最近一次留存尝试与最近一次有错误文件的失败。
Windows 事件覆盖上述时间附近及最近七天，限于与 ArtCapture.exe 有关的代码完整性、AppLocker、应用崩溃和关联签名事件。
无需联网或连接板卡。工具只读取诊断信息。报告省略账户、计算机名、常见绝对路径和完整事件正文。

如果缺少 worker-error.txt，请同时提供失败时间和更新弹窗截图。下载和助手启动前的失败有时只留在屏幕上。
若报告标出权限不足，可请管理员协助读取对应事件；换账号运行会读到另一用户的更新目录。
本工具未签署 Authenticode。若控制机拦截工具，请保留拦截提示，交管理员按现场执行策略处理。
