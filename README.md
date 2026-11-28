# ArtCapture

ArtCapture 在一个窗口控制四张或五张阿尔泰 PXIe8586 / PXIe8586-D0。可以只采一张、让多张卡各自等待触发，或选一张主卡同步触发其他参与卡。采集后可以纵向对照波形，也可以按卡和通道叠加，在同一采样位置读取电压差。程序使用 .NET Framework 4.8、WinForms 和 GDI+，面向 Windows 10/11 x64。

**[下载 v0.3.4](https://github.com/legeng49/ArtCapture/releases/tag/v0.3.4)** · [中文使用手册](docs/使用手册.md) · [功能与源码对照 / 开发维护指南](docs/开发维护指南.md) · [现场验收步骤](field/现场试机步骤.md)

![五卡纵向波形与设置侧栏，使用模拟信号](docs/images/waveforms.png)

## 第一次运行

1. 从发布页下载 `ArtCapture-Win10-x64.zip`，解压整个目录。需要检查控制机环境、模拟试机或核验 CSV 时，下载自带程序的 `ArtCapture-0.3.4-FieldKit.zip`。
2. **没有采集卡也能体验。** 在应用解压目录打开 PowerShell，运行下方命令，再点「开始采集」。把 `5` 换成 `4` 可模拟四卡。
3. **上控制机采集。** 安装阿尔泰官方板卡驱动、64 位 ART-SCOPE 运行库和 ArtDMC，双击 `ArtCapture.exe`。首次试机先核对资源名、卡号、型号与实际接线，选好参与卡和触发条件，再点击「开始采集」。

```powershell
.\ArtCapture.exe --simulate --cards 5
```

| 想完成的操作 | 从哪里进入 |
|---|---|
| 只启动原来的第 4、5 卡 | 设置页关闭第 1～3 卡的「参与采集」。波形和导出沿用原卡号。 |
| 第 4 卡显示 CH0、CH2，第 5 卡只显示 CH2 | 从波形页切到「叠加对比」，在「选通道」按卡勾选。选「已显示CH」画三条线，切到 CH2 可只比较两卡的 CH2。 |
| 比较触发时间与幅值 | 「聚焦触发」定位到预触发点 P 附近，设 A 标尺后移动光标读取 ΔN、Δt 和 ΔV。 |
| 保存本轮或回看旧波形 | 「保存全部」按本轮已完成卡各写一份 CSV，电压单位 mV。保留同名时间参数文件，下次用「打开CSV」恢复时间轴。 |

## 想修改程序

先在[开发维护指南](docs/开发维护指南.md)按功能找文件和方法，再运行对应的验收脚本。例如选通道菜单在 [OverlayWavePanel.cs](src/ArtCapture/OverlayWavePanel.cs)，复验入口是 [overlay-selection-stage.ps1](scripts/overlay-selection-stage.ps1)。实卡触发与读回在 [HardwareRound.cs](src/ArtCapture/HardwareRound.cs) 和 [NativeArtScope.cs](src/ArtCapture/NativeArtScope.cs)。

在项目根目录构建 x64 Release：

```powershell
.\scripts\build.ps1 -Platform x64
.\build\x64\Release\ArtCapture.exe --simulate --cards 5
```

首次构建所需的微软 .NET 4.8 参考程序集、离线准备方法、SDK 测试夹具及打包顺序见开发维护指南。项目自带的 `sdk-test/ART_SCOPE.dll` 用于自动化测试；实机使用阿尔泰正式驱动。


### 本地版本 0.3.7

在设备横幅打开「查看设备详情」可按面板槽位核对接线。次级工具栏提供「检查更新」。正式发布情况以 GitHub Releases 为准。
