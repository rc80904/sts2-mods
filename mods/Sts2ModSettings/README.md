# STS2 Mod 设置

在《杀戮尖塔 2》的角色选择界面，点击左上角的「Mod 设置」，然后打开需要调整的 Mod。二级页使用相同的开关、分组、滚动和返回操作，修改时调用 Mod 自身的保存方法。

| 已接入 | 可调整的内容 |
| --- | --- |
| 预言整合 | 通用、战斗外、战斗、水晶球和牌堆相关的现有开关 |
| 开局手牌整理 | 自动整理、回合中抽牌排序、局内入口和显示场景。「外观与快捷键」打开原有完整窗口。 |

冒险长度、准备状态等本局选择继续由对应的游戏界面管理。有可用设置页时才显示统一入口。已接入的旧入口会隐藏，移除本 Mod 后会恢复。兼容层已验证 OpeningHand 0.1.11 和 PrivateForeseer 1.0.11、1.0.12。后续版本可通过下面的公开约定直接接入。如果旧接口变更并无法读取，该 Mod 的旧入口仍可用。

## 其他 Mod 接入

在自己的 DLL 里添加以下类型。统一窗口在角色选择页中查找它，不需要引用 `Sts2ModSettings.dll`，也不需要在 Mod 清单上声明依赖。以下是签名和调用示例，名称与设置回调由各项目填写。

```csharp
namespace Sts2ModSettings;

public static class Provider
{
    public static (string Title, (
        string Group,
        string Label,
        Func<bool> Read,
        Func<bool, bool> Save,
        Func<bool>? Enabled
    )[] Options) GetPageV1(string language) =>
        (Localize("title", language),
        [
            (Localize("display", language), Localize("show_panel", language),
                () => Settings.ShowPanel, Settings.TrySetShowPanel, null)
        ]);
}
```

- `language` 使用游戏语言代码，例如 `zhs`、`zht`、`eng`。返回已本地化的标题、分组和选项名。传入空分组可省略分组标题。
- `Read` 读取当前值。`Save` 负责应用和保存，成功返回 `true`，失败保留旧值并返回 `false`。`Enabled` 可为空，或返回该控件当前是否可编辑。窗口在保存后重新读取本页所有选项，联动开关会同步刷新。
- 接入的是本机长期设置。读写仍由原 Mod 管理，不从窗口直接读写其他 Mod 的配置文件。每局选项、房主的联机规则和对局内的交互仍由原入口负责。
- 对已有独立选人页入口的 Mod，在迁移时与统一窗口约定稳定的按钮节点路径。统一窗口成功载入对应二级页后再隐藏它，方便 Mod 独立安装时继续使用。
- 新页面先使用统一的分组、控件和返回方式。新控件类型在此项目实现后再接入，避免每个 Mod 自带一套样式。
