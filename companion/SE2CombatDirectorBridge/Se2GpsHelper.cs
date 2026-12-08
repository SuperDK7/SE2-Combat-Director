namespace SE2CombatDirectorBridge;

using System;
using System.Reflection;
using Keen.Game2.Simulation.GameSystems.GPS;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

/// <summary>
/// Shared HUD <see cref="GPSMarker"/> creation, attachment, and cleanup helper for Phase 7 directors.
/// </summary>
internal static class Se2GpsHelper
{
    private static readonly FieldInfo? GpsDataField =
        typeof(GPSSessionComponent).GetField("_data", BindingFlags.NonPublic | BindingFlags.Instance);

    public sealed record MarkerHandle(GPSMarker Marker, GPSMarkersData OwnerData);

    public static MarkerHandle? TryCreateMarker(
        Session? serverSession,
        string name,
        string description,
        Vector3D worldPosition,
        ColorSRGB color,
        Entity? attachToEntity = null,
        Vector3? entityOffset = null,
        bool removeWithEntity = true)
    {
        if (serverSession is null || serverSession.IsUnloading) return null;

        try
        {
            var dm = Singleton<DefinitionManager>.Instance;
            if (dm is null) return null;

            var gpsComp = Se2WorldContextScanner.TryFindComponent<GPSSessionComponent>(serverSession);
            var gpsConfig = Se2DefinitionHelper.TryGetDef<GPSMarkersConfiguration>(dm, Se2DefinitionHelper.VanillaGuids.GpsMarkersConfig);
            var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
            if (gpsComp is null || gpsConfig is null || ownership is null)
            {
                return null;
            }

            var perPlayerData = GpsDataField?.GetValue(gpsComp);
            if (perPlayerData is null) return null;

            var serverData = TryResolvePlayerGpsData(perPlayerData, ownership.GetDefaultOwner());
            if (serverData is null) return null;

            var markerParams = GPSMarkerParams.PlayerPlaced(name, worldPosition, gpsConfig);
            var marker = new GPSMarker(
                type: markerParams.Type ?? gpsConfig.PlayerMadeMarkerType,
                name: name,
                description: description,
                position: worldPosition,
                icon: markerParams.Icon,
                color: color,
                alwaysShow: true,
                hidden: false,
                removeWithEntity: removeWithEntity,
                identifier: $"CD_{Guid.NewGuid():N}",
                showOnMap: true);

            serverData.GPSMarkers.Add(marker);
            if (attachToEntity is not null && serverData is GPSMarkersServerData srvGps)
            {
                srvGps.AttachToEntity(marker, attachToEntity, entityOffset ?? Vector3.Zero);
            }

            return new MarkerHandle(marker, serverData);
        }
        catch
        {
            return null;
        }
    }

    public static void TryRemoveMarker(MarkerHandle? handle)
    {
        if (handle is null) return;

        try
        {
            if (handle.OwnerData is GPSMarkersServerData srvGps)
            {
                for (var i = srvGps.GPSEntityList.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(srvGps.GPSEntityList[i].Marker, handle.Marker) ||
                        Equals(srvGps.GPSEntityList[i].Marker, handle.Marker))
                    {
                        srvGps.GPSEntityList.RemoveAt(i);
                    }
                }
            }

            handle.OwnerData.GPSMarkers.Remove(handle.Marker);
        }
        catch
        {
        }
    }

    private static GPSMarkersData? TryResolvePlayerGpsData(object perPlayerData, object playerIdentity)
    {
        try
        {
            var dataType = perPlayerData.GetType();
            foreach (var method in dataType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (!method.IsGenericMethodDefinition) continue;
                var ps = method.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType.IsInstanceOfType(playerIdentity))
                {
                    try
                    {
                        var closed = method.MakeGenericMethod(typeof(GPSMarkersServerData));
                        if (closed.Invoke(perPlayerData, [playerIdentity]) is GPSMarkersData matched)
                        {
                            return matched;
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }
        catch
        {
        }

        return null;
    }
}
