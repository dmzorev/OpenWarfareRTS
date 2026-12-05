using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

public partial class Sandbox
{
    private static readonly Vector3[] RangeCircle = Enumerable.Range(0, 97).Select(i =>
        new Vector3((float)Math.Cos(i * Math.Tau / 96), 0, (float)Math.Sin(i * Math.Tau / 96))).ToArray();
    private readonly HashSet<EntityId> _selectedEscortControllers = [];

    private void UpdateRangeOverlays(FrameExchange.FrameLease frame)
    {
        var overlay = _rtsOverlay!;
        overlay.FieldRingCount = 0;
        overlay.FieldBounds = Playfield();
        _selectedEscortControllers.Clear();
        foreach (var id in _selection.Ids)
            if (_selectionPoses.TryGetValue(id, out var drone) && drone.DroneController != default)
                _selectedEscortControllers.Add(drone.DroneController);

        uint viewer = CommandOwner;
        foreach (var pose in frame.Poses)
        {
            if (pose.Construction.Active) continue;
            uint owner = pose.Presentation.Owner;
            var audience = owner == 0 ? RangeOwners.Neutral : Controls(owner) ? RangeOwners.Own :
                SetupAllied(viewer, owner) ? RangeOwners.Allies : RangeOwners.Enemies;
            bool selected = _selection.Contains(pose.Id);
            var unit = _catalog!.Units[pose.UnitType];
            var escort = unit.EscortFor(pose.Upgrade.Completed);
            if (pose.Carrier != default && (escort is null || !pose.EscortArmed)) continue;
            var authored = _catalog.Presentations[pose.UnitType].Ranges;

            if (pose.Carrier == default && unit.Sensors is { } sensors)
            {
                DefaultRing("jam", sensors.JamRange);
                DefaultRing("stealth", sensors.StealthRange, preparing: !StealthDeployed(pose, frame.Tick));
                DefaultRing("radar", DetectorRange(unit, radar: true));
            }
            if (escort is not null) DefaultRing("drone-escort", escort.Radius);
            if (authored is not null)
                foreach (var ring in authored)
                    Draw(ring.Type, ring.Radius ?? (ring.Source == RangeOverlaySource.DroneEscort ? escort?.Radius ?? 0 : ResolveRange(unit, ring.Source)), ring,
                        ring.Source == RangeOverlaySource.Stealth && !StealthDeployed(pose, frame.Tick));

            void DefaultRing(string id, int radius, bool preparing = false)
            {
                if (radius <= 0) return;
                if (authored is not null)
                    foreach (var ring in authored) if (ring.Type == id) return;
                Draw(id, radius, null, preparing);
            }

            void Draw(string? id, int radius, RangeOverlaySettings? ring, bool preparing)
            {
                if (radius <= 0) return;
                RangeStyle? style = null;
                if (id is not null)
                    foreach (var entry in _rangeStyles)
                        if (entry.Id == id) { style = entry; break; }
                var mode = style?.ModeOverride ?? (RangeMode?)ring?.Mode ?? style?.DefaultMode ?? RangeMode.Selected;
                bool selectedForRange = selected || id == "drone-escort" && _selectedEscortControllers.Contains(pose.Id);
                if (mode == RangeMode.Hidden || mode == RangeMode.Selected && !selectedForRange) return;
                var owners = ring?.Owners is { } local ? local.Aggregate((RangeOwners)0, (mask, item) => mask | (RangeOwners)item) :
                    style?.Owners ?? (RangeOwners.Own | RangeOwners.Allies);
                if ((owners & audience) == 0) return;
                var color = style?.ColorOverride ?? (ring?.Color is { } tint ? new Color(tint) : style?.DefaultColor ?? Colors.White);
                if (preparing) color.A *= 0.33f;
                AddRangeCircle(_sprites!.DisplayPosition(pose, _displayAlpha), radius, color);
            }
        }
    }

    private void AddRangeCircle(Vector3 center, int radius, Color color)
    {
        var overlay = _rtsOverlay!;
        int at = overlay.FieldRingCount++;
        if (at == overlay.FieldRings.Count) overlay.FieldRings.Add((new Vector2[RangeCircle.Length], color));
        var points = overlay.FieldRings[at].Points;
        float distance = (float)radius / WorldPosition.UnitsPerCell;
        for (int i = 0; i < points.Length; i++) points[i] = _camera!.UnprojectPosition(center + RangeCircle[i] * distance);
        overlay.FieldRings[at] = (points, color);
    }

    private static bool StealthDeployed(EntityPose pose, long tick) =>
        !pose.Emitter.Moving && tick - pose.Emitter.DeployStartTick >= pose.Emitter.DeployTicks;

    private static int DetectorRange(UnitDefinition unit, bool radar)
    {
        int range = 0;
        if (unit.Sensors is { } sensors)
            foreach (var detector in sensors.Detectors)
                if ((detector.Channel == "radar") == radar) range = Math.Max(range, detector.Range);
        return range;
    }

    private static int ResolveRange(UnitDefinition unit, RangeOverlaySource source) => source switch
    {
        RangeOverlaySource.Radar => DetectorRange(unit, radar: true),
        RangeOverlaySource.Detector => DetectorRange(unit, radar: false),
        RangeOverlaySource.Jam => unit.Sensors?.JamRange ?? 0,
        RangeOverlaySource.Stealth => unit.Sensors?.StealthRange ?? 0,
        RangeOverlaySource.Attack => unit.Weapons.Where(m => m.Weapon.Effect == WeaponEffect.Damage).Select(m => m.Weapon.Range).DefaultIfEmpty().Max(),
        RangeOverlaySource.Guard => unit.GuardRadius ?? unit.Weapons.Where(m => m.Weapon.Effect == WeaponEffect.Damage).Select(m => m.Weapon.AcquireRange).DefaultIfEmpty().Max(),
        _ => 0
    };
}
