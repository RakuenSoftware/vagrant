// SPDX-License-Identifier: AGPL-3.0-only
using System.Runtime.CompilerServices;
using Wol.Engine;
using Wol.Engine.Host;
using Wol.Games.Vagrant.Runtime;

[assembly: WolGameApp(typeof(VagrantApp))]

namespace Wol.Games.Vagrant;

/// <summary>
/// Minimal module-initializer anchor loaded first by the host so the engine's compiled scripts register
/// before engine autoloads and startup scenes instantiate. Zero Godot references.
/// </summary>
public partial class EngineBootstrap : SceneManager
{
#pragma warning disable CA2255
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Init() => EngineRuntime.Initialize();
}
