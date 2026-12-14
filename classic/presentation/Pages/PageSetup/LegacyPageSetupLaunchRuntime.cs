using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MeloongCore;
using MeloongCore.Extensions;
using Microsoft.VisualBasic.CompilerServices;
using PCLLF.Presentation.Controls;

namespace PCLCS;

public sealed class LegacyPageSetupLaunchRuntime<TInstance> where TInstance : class {
    public readonly LegacySetupLaunchHost<TInstance> Host;
    private readonly LegacySetupLaunchMemory<TInstance> memory;
    public LegacyPageSetupLaunchRuntime(LegacySetupLaunchHost<TInstance> host) {
        Host = host;
        memory = new LegacySetupLaunchMemory<TInstance>(host.Common.Read, host.AvailableMemory, host.InstanceLoaded, host.LoadInstance, host.InstanceModable, host.InstanceOptiFine, host.InstanceIndiePath);
    }
    public double GetRam(TInstance? instance, bool useVersionJavaSetup) => memory.GetRam(instance, useVersionJavaSetup);
    public void UpdateRamType() {
        if (Host.CurrentLaunch()?.View.SliderRamCustom() is null) return;
        Host.CurrentLaunch()!.View.SliderRamCustom().IsEnabled = Conversions.ToInteger(Host.Common.Read("LaunchRamType")) == 1;
    }
}
