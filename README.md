# 系统性能

> 这是我自己用的 Windows 11 小组件，只在自己的电脑上做过验证，没有经过广泛测试。

在 Win+W 里用一张卡片查看 CPU、内存、GPU 和网络的最近 60 秒曲线。网络支持以太网和 Wi-Fi，分别显示接收和发送速率。CPU 优先读 Windows 的 `% Processor Utility`，每秒采样一次，与任务管理器的瞬时读数可能有差异。

![系统性能中号卡片预览，使用示例数据](Assets/Preview.png)

## 使用

安装后按 **Win+W → 添加小组件 → 系统性能**。卡片右上角的 **⋯** 可以切换中号和大号。也可以在开始菜单搜索「系统性能」，直接打开小组件面板。

## 构建

需要 Windows 11 x64、.NET 8 SDK 和 Windows SDK 的 `MakeAppx.exe`。

```powershell
.\Build-Package.ps1
```

打包结果在 `artifacts\SystemPerformance-x64.msix`，需要签名后才能安装。可以用自己的测试证书签名，证书主题需与 `AppxManifest.xml` 的 `Publisher` 匹配。安装和证书信任步骤见 [微软 MSIX 签名说明](https://learn.microsoft.com/en-us/windows/msix/package/sign-app-package-using-signtool)。

## 来源

`RegistrationManager.cs` 和 `WidgetProviderFactory.cs` 来自 [微软的 Windows App SDK 小组件示例](https://github.com/microsoft/WindowsAppSDK-Samples/tree/87e6982b5fad443a2918430b6802456efda7926b/Samples/Widgets/cs-console-packaged/WidgetHelper)，适用 [微软示例的 MIT 许可证](LICENSE-Microsoft.txt)。
