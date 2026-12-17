// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
extern alias classic;
extern alias classicPresentation;
using PCLCS.Applications;
using PCLLF.Wpf.Glass;
using System.Windows;
using System.Xml.Linq;
using ClassicTheme = classicPresentation::PCLLF.Presentation.Controls.ClassicTheme;

namespace PCL;

internal static class LauncherEntryPoint {
    internal static Action<string, string>? ClassicContentAction =>
        LauncherShellSession.UsesClassic ? classic::PCLLF.Classic.ClassicFrontend.Dispatch : null;

    internal static void ConfigureClassic() {
        classic::PCLLF.Classic.ClassicFrontend.OpenPlugins = BlendingPluginWindow.Open;
        classic::PCLLF.Classic.ClassicFrontend.OpenModDiagnostics = BlendingModDiagnostics.Open;
        classic::PCLLF.Classic.ClassicFrontend.Configure(CreateSchematicPreview, LauncherMarkup.PrepareFragment, LoadClassicMarkup,
            LauncherMarkup.ExpandPublicTokens, Application.PrepareWebP);
    }

    private static UIElement LoadClassicMarkup(XElement markup)
    {
        var view = LauncherMarkup.LoadFragment(markup);
        // Authored cards use this assembly's GlassMaterial, even in the classic window.
        if (view is FrameworkElement root)
            root.SetResourceReference(GlassMaterial.FallbackBrushProperty, "ColorBrushCard");
        return view;
    }

    [STAThread]
    public static int Main(string[] args) {
        if (args is [LocalSkinServiceProcess.Command]) {
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            return LocalSkinServiceProcess.RunWorkerAsync(input, output).GetAwaiter().GetResult();
        }

        if (Environment.ProcessPath is { } executable)
            MeloongCore.Paths.ExecutableDirectory = Path.GetDirectoryName(executable);
        Application.Main();
        return Environment.ExitCode;
    }

    /// <summary>
    /// The 3D schematic viewer for the classic window. The classic frontend places it in its own in-window dialog,
    /// which also supplies the theme brushes, so no separate OS window is opened.
    /// </summary>
    private static FrameworkElement CreateSchematicPreview(PCLCS.InstanceResourceEntryData entry,
        Func<CancellationToken, Task<SchematicKit.SchematicSession>> load, Action close, Action<Func<FrameworkElement>> showDetails)
    {
        var preview = new GlassSchematicPreview(entry, close, load, showDetails, (ClassicTheme.CardRadius, ClassicTheme.ControlRadius));
        // The classic window has no wallpaper material, so this assembly's glass panels paint their fallback base instead
        // of their fill (the default is near-white). Give them the classic panel colour; the classic host maps the palette.
        preview.SetResourceReference(GlassMaterial.FallbackBrushProperty, "ColorBrushPopup");
        return preview;
    }
}
