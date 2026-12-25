# 小米平板投屏

把 Android 平板（小米平板 5 及同类设备）的屏幕投到 Windows 电脑的小工具。单个 C#/WPF 程序，双击即用，界面中文，无需安装。

| USB 有线投屏 | 同一 Wi-Fi 投屏 |
| :---: | :---: |
| ![USB 有线投屏](screenshots/usb.png) | ![同一 Wi-Fi 投屏](screenshots/wifi.png) |

## 功能

- **USB 有线投屏**：调用官方 [scrcpy](https://github.com/Genymobile/scrcpy)，通过数据线直连，延迟低、不经过 Wi-Fi。支持「只看画面」「同步声音」「保持常亮」，以及 1080p / 原画 / 720p 三档画质。可在程序内通过 Winget 安装 scrcpy。
- **同一 Wi-Fi 投屏**：平板运行 [ScreenStream](https://github.com/dkrivoruchko/ScreenStream) 的「本地 / Local (MJPEG)」模式，电脑填入平板显示的局域网地址，用 Edge 应用窗口或默认浏览器查看。
- **传安装包**：内置 ScreenStream 4.5.4 的 F-Droid 安装包与 SHA-256 校验，可启动本机 Python 临时服务器，让平板浏览器输入地址下载。
- **安全限制**：只接受私有 IPv4 地址（10/8、172.16/12、192.168/16）；传输服务只监听局域网、最长 10 分钟、只提供校验通过的安装包；Wi-Fi 画面为 HTTP 明文，建议只在可信的家庭 Wi-Fi 或个人热点上使用。

## 快速开始

1. 克隆或下载本仓库，保持目录结构完整，双击运行 `小米平板投屏.exe`。
2. **USB 模式**：在平板开启「USB 调试」，用支持数据传输的数据线连接电脑，并在平板弹窗中允许调试。电脑端点「安装 scrcpy」（Winget），或把 scrcpy 解压到 `tools\scrcpy\`，然后点「刷新设备」。
3. **Wi-Fi 模式**：在平板安装 ScreenStream 4.5.4，选择「本地 / Local (MJPEG)」并开始共享；电脑填写平板上显示的 `http://192.168.x.x:8080`，点「打开画面」。

详细步骤、注意事项和常见问题见 [使用说明.md](使用说明.md)。

## 运行环境

- Windows 10 / 11 x64（程序用 .NET Framework 4.x 的 WPF 编译，Windows 自带，无需额外安装）
- USB 模式：需要 scrcpy 2.0+（推荐最新版，内含 adb），平板开启 USB 调试
- Wi-Fi 模式：需要平板安装 ScreenStream 4.5.4
- 「传安装包」：需要电脑安装 Python 3（含 tkinter）并连接 Wi-Fi

> **已知限制**：`Mirror.cs` 第 113 行目前把 Python 路径写死为 `D:\Program Files\Python\python.exe`。如果 Python 不在这个位置，「传安装包」会提示缺少工具；修改该路径后重新运行 `build.ps1` 即可。

## 从源码构建

需要 Windows 自带的 .NET Framework 4.x（`csc.exe`）。

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

生成 `小米平板投屏.exe`；脚本会把 `home.xaml`、`app.ico`、`tuna.png`、`nju.png` 嵌入程序。仓库中已包含一份编译好的 exe，也可以随时按上面的命令重新编译。

自检（检查地址解析、scrcpy 参数和界面布局）：

```powershell
.\小米平板投屏.exe --self-test
```

## 文件说明

| 文件 | 说明 |
| --- | --- |
| `Mirror.cs` | 主程序逻辑：WPF 界面、scrcpy 调用、局域网连接、安装包传输 |
| `home.xaml` | 主窗口界面布局 |
| `build.ps1` | 使用系统自带 `csc.exe` 编译并嵌入资源 |
| `transfer.py` | 临时 HTTP 文件传输服务（校验 APK 哈希、限制局域网地址） |
| `小米平板投屏.exe` | 编译好的程序（可由 `build.ps1` 重新生成） |
| `ScreenStream-4.5.4.apk` | 平板端 ScreenStream 安装包（F-Droid 版） |
| `tuna.png` / `nju.png` | APK 下载二维码（清华 / 南大镜像） |
| `app.ico` | 程序图标 |
| `使用说明.md` | 详细使用说明 |
| `screenshots/` | 界面截图 |

## 许可证

本仓库的原创代码以 [MIT](LICENSE) 许可证发布。仓库中附带的第三方组件遵循各自许可证，详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

本项目为个人开源工具，与小米公司无关。
