// SPDX-License-Identifier: AGPL-3.0-only
using Godot;

namespace Wol.Games.Vagrant.Editor;

/// <summary>
/// Puts the shared engine's native library where a phone expects it.
/// </summary>
/// <remarks>
/// On a desktop the library is a project resource beside its descriptor and the engine loads it
/// from there. A phone loads a native library as a native object of the application: Android from
/// the application's own <c>lib</c> directory, iOS from the application bundle. The exporter
/// copies a library into those places only when it is told to, so this plugin registers the
/// engine's mobile library as a shared object for the export that asks for one.
/// </remarks>
[Tool]
public partial class MobileNative : EditorPlugin
{
    private MobileNativeLibrary _library = null!;

    public override void _EnterTree()
    {
        _library = new MobileNativeLibrary();
        AddExportPlugin(_library);
    }

    public override void _ExitTree()
    {
        RemoveExportPlugin(_library);
    }
}
