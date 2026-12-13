namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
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

    /// <summary>
    /// Finds and removes orphaned Combat Director Wingman GPS markers (e.g. persisted into a save before a crash)
    /// that are not owned by <paramref name="activeMarkers"/>, returning any attached NPC entities for safe despawning.
    /// Never touches player-created markers or vanilla Keen NPCs.
    /// </summary>
    public static (IReadOnlyList<Entity> AttachedEntities, int RemovedMarkers) CollectAndRemoveOrphanedWingmanMarkers(
        Session? serverSession,
        IReadOnlySet<GPSMarker> activeMarkers)
    {
        var attachedEntities = new List<Entity>();
        var removedMarkers = 0;

        if (serverSession is null || serverSession.IsUnloading)
        {
            return (attachedEntities, 0);
        }

        try
        {
            var gpsComp = Se2WorldContextScanner.TryFindComponent<GPSSessionComponent>(serverSession);
            var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
            if (gpsComp is null || ownership is null)
            {
                return (attachedEntities, 0);
            }

            var perPlayerData = GpsDataField?.GetValue(gpsComp);
            if (perPlayerData is null)
            {
                return (attachedEntities, 0);
            }

            var serverData = TryResolvePlayerGpsData(perPlayerData, ownership.GetDefaultOwner());
            if (serverData is null)
            {
                return (attachedEntities, 0);
            }

            var seenEntities = new HashSet<Entity>(ReferenceEqualityComparer.Instance);
            var markersToRemove = new HashSet<GPSMarker>(ReferenceEqualityComparer.Instance);

            if (serverData is GPSMarkersServerData srvGps)
            {
                for (var i = srvGps.GPSEntityList.Count - 1; i >= 0; i--)
                {
                    var pair = srvGps.GPSEntityList[i];
                    var marker = pair?.Marker;
                    if (marker is null || IsMarkerTracked(marker, activeMarkers) || !IsWingmanCombatDirectorMarker(marker))
                    {
                        continue;
                    }

                    if (pair!.Entity is { } attached && Se2DefinitionHelper.IsEntityActive(attached) && seenEntities.Add(attached))
                    {
                        attachedEntities.Add(attached);
                    }

                    markersToRemove.Add(marker);
                    srvGps.GPSEntityList.RemoveAt(i);
                }
            }

            for (var i = serverData.GPSMarkers.Count - 1; i >= 0; i--)
            {
                var marker = serverData.GPSMarkers[i];
                if (marker is null || IsMarkerTracked(marker, activeMarkers))
                {
                    continue;
                }

                if (markersToRemove.Contains(marker) || IsWingmanCombatDirectorMarker(marker))
                {
                    serverData.GPSMarkers.RemoveAt(i);
                    removedMarkers++;
                }
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("GPS", "Could not sweep orphaned Wingman GPS markers.", ex);
        }

        return (attachedEntities, removedMarkers);
    }

    /// <summary>
    /// Removes orphaned non-wingman Combat Director GPS markers (<c>Identifier</c> starting with <c>CD_</c>,
    /// such as saved Supply Drops, Convoys, Bunkers, VIP Rescue, Nemesis, or Meltdown zones) after encounter
    /// controllers have reset. Never touches player-created GPS markers or active allied wingman markers.
    /// </summary>
    public static int RemoveOrphanedEncounterMarkers(Session? serverSession)
    {
        if (serverSession is null || serverSession.IsUnloading)
        {
            return 0;
        }

        var removed = 0;
        try
        {
            var gpsComp = Se2WorldContextScanner.TryFindComponent<GPSSessionComponent>(serverSession);
            var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
            if (gpsComp is null || ownership is null)
            {
                return 0;
            }

            var perPlayerData = GpsDataField?.GetValue(gpsComp);
            if (perPlayerData is null)
            {
                return 0;
            }

            var serverData = TryResolvePlayerGpsData(perPlayerData, ownership.GetDefaultOwner());
            if (serverData is null)
            {
                return 0;
            }

            if (serverData is GPSMarkersServerData srvGps)
            {
                for (var i = srvGps.GPSEntityList.Count - 1; i >= 0; i--)
                {
                    var marker = srvGps.GPSEntityList[i]?.Marker;
                    if (marker is not null && IsNonWingmanCombatDirectorMarker(marker))
                    {
                        srvGps.GPSEntityList.RemoveAt(i);
                    }
                }
            }

            for (var i = serverData.GPSMarkers.Count - 1; i >= 0; i--)
            {
                var marker = serverData.GPSMarkers[i];
                if (marker is not null && IsNonWingmanCombatDirectorMarker(marker))
                {
                    serverData.GPSMarkers.RemoveAt(i);
                    removed++;
                }
            }
        }
        catch (Exception ex)
        {
            BridgeDiagnosticsLogger.Warn("GPS", "Could not sweep orphaned encounter GPS markers.", ex);
        }

        return removed;
    }

    private static bool IsMarkerTracked(GPSMarker candidate, IReadOnlySet<GPSMarker> activeMarkers)
    {
        if (activeMarkers.Contains(candidate))
        {
            return true;
        }

        var candidateId = candidate.Identifier;
        if (string.IsNullOrEmpty(candidateId))
        {
            return false;
        }

        foreach (var active in activeMarkers)
        {
            if (string.Equals(active.Identifier, candidateId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWingmanCombatDirectorMarker(GPSMarker marker)
    {
        var id = marker.Identifier;
        if (string.IsNullOrEmpty(id) || !id.StartsWith("CD_", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var desc = marker.Description ?? string.Empty;
        var name = marker.Name ?? string.Empty;
        return desc.StartsWith("Allied SPERA Wingman", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("★ ", StringComparison.Ordinal);
    }

    private static bool IsNonWingmanCombatDirectorMarker(GPSMarker marker)
    {
        var id = marker.Identifier;
        return !string.IsNullOrEmpty(id) &&
               id.StartsWith("CD_", StringComparison.OrdinalIgnoreCase) &&
               !IsWingmanCombatDirectorMarker(marker);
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
