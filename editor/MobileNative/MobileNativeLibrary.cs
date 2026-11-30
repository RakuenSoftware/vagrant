// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Godot;

namespace Wol.Games.Vagrant.Editor;

/// <summary>
/// Registers the engine's native library with the exporter for the platform being built.
/// </summary>
[Tool]
public partial class MobileNativeLibrary : EditorExportPlugin
{
    /// <summary>Where the engine's native libraries sit beside their descriptor.</summary>
    private const string LibraryDirectory = "res://addons/wol_engine/native/bin/";

    /// <summary>The engine's Android library, built by the NDK for arm64.</summary>
    private const string AndroidLibrary = "libspatial.android.template_release.arm64.so";

    /// <summary>The engine's iOS library, built by Xcode for arm64.</summary>
    private const string IosLibrary = "libspatial.ios.template_release.arm64.dylib";

    public override string _GetName() => "MobileNativeLibrary";

    public override void _ExportBegin(string[] features, bool isDebug, string path, uint flags)
    {
        if (Array.IndexOf(features, "android") >= 0)
        {
            // Android takes the library as a native object of its own architecture.
            AddSharedObject(ProjectSettings.GlobalizePath(LibraryDirectory + AndroidLibrary), new[] { "arm64" }, "");
        }
        else if (Array.IndexOf(features, "ios") >= 0)
        {
            // iOS takes the library as a framework inside the application bundle, which the
            // exporter builds from the library and embeds in the bundle's Frameworks directory.
            AddAppleEmbeddedPlatformEmbeddedFramework(ProjectSettings.GlobalizePath(LibraryDirectory + IosLibrary));
        }
    }

    public override void _ExportFile(string path, string type, string[] features)
    {
        if (Array.IndexOf(features, "android") < 0 && Array.IndexOf(features, "ios") < 0)
        {
            return;
        }
        // The phone's package carries the library as its own native code, and not as a project
        // resource. The exporter placed it there already.
        if (path.GetFile().StartsWith("libspatial."))
        {
            Skip();
        }
    }
}
