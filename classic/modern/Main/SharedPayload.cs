// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Reflection;
using System.Resources;

namespace PCL.My.Resources;

// The two frontends run in one product and use the same help archive and installation tools.
internal static class Resources
{
    internal static ResourceManager ResourceManager { get; } = new("PCL.Resources", Assembly.Load("LivingPCL"));
    internal static CultureInfo Culture { get; set; }
    internal static byte[] Custom => (byte[])ResourceManager.GetObject("Custom", Culture)!;
    internal static byte[] ForgeInstaller => (byte[])ResourceManager.GetObject("ForgeInstaller", Culture)!;
    internal static byte[] Help => (byte[])ResourceManager.GetObject("Help", Culture)!;
    internal static byte[] libwebp64 => (byte[])ResourceManager.GetObject("libwebp64", Culture)!;
    internal static byte[] Transformer => (byte[])ResourceManager.GetObject("Transformer", Culture)!;
}
