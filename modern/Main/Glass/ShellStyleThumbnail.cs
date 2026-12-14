// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PCL;

/// <summary>Theme resource keys a <see cref="ShellStyleThumbnail"/> paints with, so it follows each shell's palette.</summary>
internal sealed record ShellStylePalette(string Panel, string Block, string Accent, string Soft);

/// <summary>
/// Abstract, geometric pictures of the two launcher layouts for the 界面样式 choice (shared by both shells).
/// The workbench: a narrow rail, the body with its side panel and content tiles, and the window-button capsule set
/// off the body's top-right corner. The classic window: an accent title bar with its page tabs, the sidebar card on
/// the left and stacked cards on the right.
/// </summary>
internal static class ShellStyleThumbnail
{
    private const double Width = 160, Height = 100;

    internal static FrameworkElement Build(bool classic, ShellStylePalette palette)
    {
        var canvas = new Canvas { Width = Width, Height = Height, SnapsToDevicePixels = true };
        if (classic) DrawClassic(canvas, palette); else DrawWorkbench(canvas, palette);
        return new Viewbox { Child = canvas, Stretch = Stretch.Uniform, IsHitTestVisible = false };
    }

    private static void DrawWorkbench(Canvas canvas, ShellStylePalette palette)
    {
        Block(canvas, 4, 8, 16, 88, 5, palette.Panel);                       // rail
        for (int index = 0; index < 4; index++) Block(canvas, 8, 16 + index * 11, 8, 6, 2, index == 0 ? palette.Accent : palette.Block);
        Block(canvas, 8, 84, 8, 8, 4, palette.Soft);                       // account head
        Block(canvas, 24, 8, 128, 88, 6, palette.Panel);                    // body
        Block(canvas, 30, 15, 38, 74, 4, palette.Block);                    // side panel
        Block(canvas, 41, 30, 16, 16, 3, palette.Soft);                     // instance icon
        Block(canvas, 35, 52, 28, 4, 2, palette.Soft);
        Block(canvas, 36, 62, 26, 9, 4.5, palette.Accent);                  // launch button
        Block(canvas, 74, 15, 72, 18, 3, palette.Block);                    // content tiles
        Block(canvas, 74, 37, 72, 18, 3, palette.Block);
        Block(canvas, 74, 59, 34, 30, 3, palette.Block);
        Block(canvas, 112, 59, 34, 30, 3, palette.Block);
        Block(canvas, 126, 3, 31, 10, 5, palette.Soft);                     // window-button capsule
    }

    private static void DrawClassic(Canvas canvas, ShellStylePalette palette)
    {
        Block(canvas, 4, 8, 152, 88, 5, palette.Panel);                     // window
        Block(canvas, 4, 8, 152, 17, 5, palette.Accent);                    // title bar
        Block(canvas, 4, 18, 152, 7, 0, palette.Accent);                    //   (square bottom edge)
        Block(canvas, 9, 14, 14, 5, 2, palette.Soft);                       //   logo
        for (int index = 0; index < 5; index++) Block(canvas, 52 + index * 15, 14, 11, 5, 2.5, index == 0 ? palette.Panel : palette.Soft);
        Block(canvas, 9, 30, 42, 60, 4, palette.Block);                     // sidebar card
        for (int index = 0; index < 4; index++) Block(canvas, 14, 37 + index * 10, index == 0 ? 30 : 26, 5, 2, index == 0 ? palette.Accent : palette.Soft);
        Block(canvas, 56, 30, 95, 26, 4, palette.Block);                    // cards
        Block(canvas, 61, 36, 30, 4, 2, palette.Soft);
        Block(canvas, 56, 60, 95, 30, 4, palette.Block);
        Block(canvas, 61, 66, 40, 4, 2, palette.Soft);
        Block(canvas, 120, 78, 26, 7, 3.5, palette.Accent);
    }

    private static void Block(Canvas canvas, double x, double y, double width, double height, double radius, string brush)
    {
        var shape = new Rectangle { Width = width, Height = height, RadiusX = radius, RadiusY = radius };
        shape.SetResourceReference(Shape.FillProperty, brush);
        Canvas.SetLeft(shape, x);
        Canvas.SetTop(shape, y);
        canvas.Children.Add(shape);
    }
}
