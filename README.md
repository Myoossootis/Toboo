# toboo

Windows 桌面陪伴机器人原型：在一个界面中完成 AI 对话、摄像头预览、面部表情线索分析和设备管理。

**[下载最新 Windows x64 版本](https://github.com/Myoossootis/Toboo/releases/latest)** · [开始使用](docs/getting-started.md) · [更新日志](CHANGELOG.md) · [开发说明](docs/development.md) · [架构](docs/architecture.md) · [边界检查与保护](docs/safety.md)

[2026-12-13 源码更新](CHANGELOG.md#2026-12-13)修复了语音指令误触发、DeepSeek 纠错和 Harness 消息确认问题。版本说明见 [v0.3.5](docs/releases/v0.3.5.md) 和 [v0.3.4](docs/releases/v0.3.4.md)。

## 启动

下载 Release 中的 `toboo-版本号-win-x64-portable.zip`，**完整解压后双击 `toboo.exe`**。便携包自带 .NET 运行时，无需安装 SDK。

从源码运行：安装 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)，双击仓库根目录的 **`start-toboo.cmd`**，或执行：

```powershell
./scripts/start-toboo.ps1
```

源码使用 ICS43432 语音输入前，执行 `./scripts/prepare-speech-model.ps1` 准备本地识别模型；接线与配置见 [麦克风说明](docs/microphone.md)。

源码主入口是 [`src/Toboo.Desktop/Program.cs`](src/Toboo.Desktop/Program.cs)，解决方案是 [`Toboo.sln`](Toboo.sln)。

## 功能与状态

| 功能 | 当前能力 |
| --- | --- |
| 陪伴对话 | 在 toboo 内输入、接收流式回复、停止生成、切换模型、管理会话；通过独立的 DeepSeek Harness 桥接插件连接模型服务 |
| 视觉 | 图片、录像和 USB 摄像头；本地 YuNet 人脸检测、目标锁定和画面标注 |
| 表情线索 | 愤怒、厌恶、恐惧、开心、中性、悲伤、惊讶七类；区分稳定结果与持续弱线索的「表情倾向」，支持时间确认和失效清除 |
| 设备与设置 | 下拉选择串口、设备连接、三步快速准备与跟随；详细参数默认折叠，高级工作台保留实验工具 |
| 硬件原型 | 独立 ESP32 舵机固件、UNO 传感器遥测和可复现的合成数据回放；便携版自带串口运行环境，接线和参数需按设备核对 |
| 表情屏 | [Uno + I²C LCD1602](docs/lcd.md) 独立播放待机眨眼、思考、回应和笑脸动画，接收 toboo 的对话与视觉状态 |
| 视觉标定与空间感知 | 左侧独立入口提供[照片与 USB 摄像头空间预览](docs/aruco-sonar-map.md)，本机 MiDaS 相对深度、可旋转彩色点云，以及固定 ArUco 定位后的轨迹、Uno 超声波回波和近障提示 |
| [语音](docs/microphone.md) | 电脑和 ICS43432 麦克风支持本地识别与连续对话。连续语音可单独开启 DeepSeek 文字纠错，按住说话时 ICS43432 还可选 DeepSeek ASR，默认先核对文字 |
| ICS43432 | [ESP32-S3 I²S 采音](docs/microphone.md)，与云台共享串口；本地识别离线运行，云端识别需在软件内配置自己的 API Key，需要合并固件及实物接线 |

面部表情分类描述可见线索，不能判断人的真实心理情绪。图像分析在本地运行；使用 AI 对话时，对话文本会交给 Harness 配置的模型服务。选择 DeepSeek ASR 时录音上传至其服务，启用云端纠错时转写文字也会上传；本地识别不上传录音。相机画面不会通过聊天桥自动上传，表情结果也不会自动控制执行器。

## AI 对话

先安装并配置 DeepSeek Harness 的模型服务，再安装本仓库附带的独立桥接插件。聊天界面始终在 **toboo** 中，Harness 提供后台模型连接。

源码版使用 `scripts/install-toboo-harness.ps1`，便携版使用 `app/scripts/install-toboo-harness.ps1`。首次安装后，从系统托盘退出并重新打开 Harness。完整步骤见 [Harness 接入](docs/harness.md)。

## 硬件连接

![UNO 与 LCD1602 四线接线示意](docs/images/uno-lcd-wiring.svg)

| LCD1602（5V I²C 版） | UNO R3 |
| --- | --- |
| GND | GND |
| VCC | 5V |
| SDA | A4 / SDA |
| SCL | A5 / SCL |

断开 USB 后接线，按模块丝印核对引脚；示意线色不代表实际线色。UNO 屏幕和 ESP32 云台分别通过各自的 USB 连接电脑，使用不同串口。

<table>
  <tr><th>UNO + LCD1602 实物</th><th>ESP32 + 驱动板 + 云台实物</th></tr>
  <tr>
    <td width="50%"><img src="docs/images/uno-lcd1602-photo.jpg" width="460" alt="UNO 通过四线连接 LCD1602 的原始实物照片" /></td>
    <td width="50%"><img src="docs/images/esp32-pan-tilt-photo.jpg" width="460" alt="ESP32、舵机驱动板和摄像头云台的原始实物照片" /></td>
  </tr>
</table>

照片按双栏排版，保留原始元件和接线。具体供电、电平和端子定义以 [硬件接口](docs/hardware.md) 与 [LCD 使用说明](docs/lcd.md) 为准，不凭照片推断隐藏针脚。LCD 仅显示表情，不触发云台运动。

## 源码布局

```text
src/
  Toboo.Desktop/     Avalonia 桌面入口、页面、视图模型和界面服务
  Toboo.Cli/         无界面的视觉实验与传感器工具
  Toboo.Core/        纯算法、状态机和数据模型
  Toboo.Vision/      OpenCV 图像处理、检测、表情推理和原生缓冲
  Toboo.Runtime/     日志、传感器回放和主机串口工具调用
tests/              算法、图像和桌面交互测试
integrations/       独立 Harness 桥接插件及其测试
firmware/           ESP32 / UNO 固件、协议和主机工具
models/             固定版本的离线模型及来源信息
scripts/            启动、验证、固件构建与发布脚本
docs/               面向使用者和贡献者的说明
```

## 开发与验证

支持 Windows x64，使用 .NET 8 CLI 和固定版本依赖。完整验证还需要 Node.js 20 或更新版本。

```powershell
dotnet restore Toboo.sln --locked-mode
dotnet build Toboo.sln -c Release --no-restore
./scripts/verify.ps1
```

验证默认使用合成输入，不驱动物理执行器。真实相机、串口、电源和机械运动需要独立测试，不能从单元测试结果推断。更多说明见 [开发与验证](docs/development.md)、[硬件接口](docs/hardware.md) 和 [贡献指南](CONTRIBUTING.md)。

## 依赖与许可

未另行标注的项目原创代码和文档采用 [Toboo Attribution License 1.0](LICENSE)。**使用本项目原创代码时，必须保留许可与版权声明，并在项目 README、致谢或第三方声明中引用 [toboo 原仓库](https://github.com/Myoossootis/Toboo)**；介绍该工作的论文、报告和演示也需注明来源。允许修改、再发布和商用；仅运行未修改的程序不要求公开引用。具体范围、引用示例及历史授权说明见 [代码使用与项目引用](docs/licensing.md)，GitHub 引用信息见 [CITATION.cff](CITATION.cff)。

这是自定义署名许可证，并非标准 MIT。第三方组件、模型以及已有单独授权的部分保留各自许可；来源与再分发声明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) 与 [`licenses/`](licenses/)。
