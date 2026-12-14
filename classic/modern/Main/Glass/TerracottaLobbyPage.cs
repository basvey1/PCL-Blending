// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Controls;
using PCLLF.Wpf.Glass;

namespace PCL;

internal sealed class TerracottaLobbyPage : MyPageRight
{
    internal TerracottaLobbyController Controller { get; }
    internal MyPageLeft Navigation { get; }
    private readonly ClassicTerracottaLobbyView view;
    private readonly MyListItem[] commands;

    internal TerracottaLobbyPage(FormMain owner)
    {
        Controller = new TerracottaLobbyController(owner);
        // Same metrics as the settings sidebar: 36 px rows, 0.8 icon scale, 35 px right padding, 152 px minimum width.
        var list = new StackPanel { Margin = new Thickness(0, 12, 0, 12), MinWidth = 152 };
        Navigation = new MyPageLeft { Children = { list } };
        commands = SidebarItems().Select((item, i) => {
            var command = new MyListItem { Title = item.Label, Logo = item.IconData, LogoScale = 0.8, Type = MyListItem.CheckType.Clickable,
                Height = 36, MinPaddingRight = 35, IsScaleAnimationEnabled = false };
            command.Click += (_, _) => SidebarItems()[i].Invoked();
            list.Children.Add(command);
            return command;
        }).ToArray();
        // Classic cards and buttons over the same controller the workbench lobby uses.
        view = new ClassicTerracottaLobbyView(Controller);
        Child = view.Root;
        PanScroll = "PanLobbyScroll";
        NameScope.SetNameScope(this, new NameScope());
        RegisterName(PanScroll, view.Root);
        Controller.Changed += RefreshNavigation;
        PageEntering += Controller.BeginObserving;
        PageEntering += view.Start;
        PageLeaving += Controller.EndObserving;
        PageLeaving += view.Stop;
        owner.Closed += (_, _) => OnLauncherExit();
        RefreshNavigation();
    }

    private void RefreshNavigation()
    {
        var items = SidebarItems();
        for (int i = 0; i < commands.Length; i++) {
            commands[i].IsEnabled = items[i].IsEnabled;
            commands[i].Opacity = items[i].IsEnabled ? 1 : .45;
            commands[i].Checked = items[i].IsSelected;
        }
    }

    internal void OnLauncherExit()
    {
        Controller.Changed -= RefreshNavigation;
        Controller.OnLauncherExit();
        view.Dispose();
    }

    internal IReadOnlyList<GlassSidebarItem> SidebarItems()
    {
        bool lobby = Controller.Section == TerracottaLobbyController.LobbySection.Lobby;
        return [
            new() { Label = "创建房间", IconData = "M11,2 H13 V11 H22 V13 H13 V22 H11 V13 H2 V11 H11 Z", IsEnabled = Controller.CanChooseFlow,
                IsSelected = lobby && Controller.Flow == TerracottaLobbyController.LobbyFlow.Create,
                Invoked = () => Controller.ChooseFlow(TerracottaLobbyController.LobbyFlow.Create) },
            new() { Label = "加入房间", IconData = ModBase.Logo.IconButtonOpen, IsEnabled = Controller.CanChooseFlow,
                IsSelected = lobby && Controller.Flow == TerracottaLobbyController.LobbyFlow.Join,
                Invoked = () => Controller.ChooseFlow(TerracottaLobbyController.LobbyFlow.Join) },
            new() { Label = "组件更新", IconData = ModBase.Logo.IconButtonRefresh, IsEnabled = true, IsSelected = !lobby,
                Invoked = () => Controller.ShowSection(TerracottaLobbyController.LobbySection.Updates) }
        ];
    }
}
