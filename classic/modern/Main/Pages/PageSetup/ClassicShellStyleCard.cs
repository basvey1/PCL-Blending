// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using PCLLF.Presentation.Controls;

namespace PCL;

/// <summary>
/// 设置 → 个性化 → 界面样式 as its own classic card: the workbench on the left and the classic window on the right,
/// each with an abstract picture of its layout (<see cref="ShellStyleThumbnail"/>). The layout in use is outlined;
/// choosing the other one switches at once, through the same request as the original 界面样式 selector.
/// </summary>
internal static class ClassicShellStyleCard
{
    internal static void Install(PageSetupUI page, FrameworkElement? originalRow)
    {
        if (originalRow is not null) originalRow.Visibility = Visibility.Collapsed;
        var card = new MyCard { Title = "界面样式", Margin = new Thickness(0, 15, 0, 0) };
        var choices = new UniformGrid { Columns = 2, Margin = new Thickness(25, 42, 25, 18) };
        var palette = new ShellStylePalette("ColorBrush7", "ColorBrush8", "ColorBrush3", "ColorBrush6");
        var refreshers = new List<Action>();
        foreach (var (id, title, note) in new[] { (1, "现代工作台", "窄导航栏、磨砂面板与分栏布局"), (0, "经典界面", "顶部标题栏、左侧栏与卡片布局") })
        {
            FrameworkElement picture = ShellStyleThumbnail.Build(id == 0, palette);
            picture.Height = 104;
            var name = new TextBlock { Text = title, FontSize = 14, Margin = new Thickness(2, 12, 0, 0) };
            var caption = new TextBlock { Text = note, FontSize = 12, Opacity = .65, Margin = new Thickness(2, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            var badge = new Border {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2, 8, 3), BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 12, 0, 0),
                Child = new TextBlock { Text = "正在使用", FontSize = 11 }
            };
            badge.SetResourceReference(Border.BorderBrushProperty, "ColorBrush3");
            ((TextBlock)badge.Child).SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush3");
            var tile = new Tile {
                CornerRadius = new CornerRadius(ClassicTheme.CardRadius), BorderThickness = new Thickness(1.5), Padding = new Thickness(14, 14, 14, 12),
                Margin = new Thickness(id == 1 ? 0 : 7, 0, id == 1 ? 7 : 0, 0), Cursor = System.Windows.Input.Cursors.Hand,
                Child = new StackPanel { Children = { picture, new StackPanel { Orientation = Orientation.Horizontal, Children = { name, badge } }, caption } }
            };
            int value = id;
            bool Current() => value == 0; // this card lives in the classic window
            void Paint()
            {
                bool current = Current();
                tile.SetResourceReference(Border.BorderBrushProperty, current ? "ColorBrush3" : tile.IsMouseOver ? "ColorBrush6" : "ColorBrushTransparent");
                tile.SetResourceReference(Border.BackgroundProperty, tile.IsMouseOver && !current ? "ColorBrushBg1" : "ColorBrushSemiTransparent");
                name.SetResourceReference(TextBlock.ForegroundProperty, current ? "ColorBrush2" : "ColorBrush1");
                badge.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
            }
            void Choose()
            {
                if (Current()) return;
                Logger.Info("选择界面样式：" + title);
                PCLLF.Classic.ClassicFrontend.TryRequestStyle(value.ToString());
            }
            tile.Activate = Choose;
            tile.MouseEnter += (_, _) => Paint();
            tile.MouseLeave += (_, _) => Paint();
            tile.MouseLeftButtonUp += (_, args) => { args.Handled = true; Choose(); };
            ClassicControlAccess.Attach(tile, Choose, ClassicTheme.CardRadius);
            AutomationProperties.SetName(tile, title);
            refreshers.Add(Paint);
            choices.Children.Add(tile);
        }
        card.Children.Add(choices);
        page.PanMain.Children.Insert(0, card);
        refreshers.ForEach(paint => paint());
    }

    /// <summary>A style tile, exposed to UI Automation as a button.</summary>
    private sealed class Tile : Border
    {
        internal Action Activate { get; set; } = () => { };
        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() =>
            new ClassicControlPeer(this, () => ClassicControlRole.Button, () => AutomationProperties.GetName(this), () => Activate());
    }
}
