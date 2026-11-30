// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;
using Wol.Games.Vagrant.Field;

internal static class GameplayCameraContracts
{
    public static void Check()
    {
        var camera = new GameplayCamera { Bounds = new CameraBounds(0, 0, 10, 10) };
        camera.Place(new Vector3(50, 0, 50));
        // Margin for Near (0x600 = 1536) is 1536 * 360 / 2304 = 240; room is 0..1280 so LookAt clamps to 240.
        if (camera.LookAt != new Vector3(240, -GameplayCamera.LookHeight, 240))
            throw new InvalidOperationException($"Room camera bounds did not clamp LookAt (got {camera.LookAt}).");

        float startYaw = camera.Yaw;
        camera.Step(new Vector3(50, 0, 50), turn: 1, zoom: true);
        for (int i = 0; i < 40; i++) camera.Step(new Vector3(50, 0, 50), turn: 0, zoom: false);
        if (camera.Yaw != (startYaw + 512) % 4096 || camera.Distance != GameplayCamera.Far)
            throw new InvalidOperationException($"Octant turn or zoom did not settle (yaw {camera.Yaw}, distance {camera.Distance}).");

        camera.Act(new Vector3(300, -50, 300), view: 1);
        for (int i = 0; i < 20; i++) camera.Step(new Vector3(50, 0, 50), turn: 0, zoom: false);
        if (!camera.Settled || camera.Projection != 768 || camera.Distance != GameplayCamera.Near)
            throw new InvalidOperationException("Close-in action camera did not settle at projection 768 and near distance.");

        camera.EndAction();
        for (int i = 0; i < 10; i++) camera.Step(new Vector3(50, 0, 50), turn: 0, zoom: false);
        if (camera.Projection != GameplayCamera.DefaultProjection || camera.Distance != GameplayCamera.Far)
            throw new InvalidOperationException("Camera did not return to default projection and target distance after action.");

        camera.Yaw = 0;
        if (MathF.Abs(camera.Heading(new Vector2(0, -1)) - 0) > 0.01f ||
            MathF.Abs(camera.Heading(new Vector2(1, 0)) - 1024) > 0.01f)
            throw new InvalidOperationException("Stick heading did not align with camera yaw.");
        Console.WriteLine("GAMEPLAY_CAMERA_CONTRACTS_OK: bounds clamp, octant turning, zoom, action view and stick heading");
    }
}
