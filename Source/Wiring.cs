using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace AIPawn
{
    // Power cables: anything of hers that wants power but sits on no powered net gets a conduit laid to it,
    // from the nearest generator, battery or cable that carries power (shortest way round walls and rock).
    public partial class PawnBrain
    {
        int wireTick = -999999;
        const int MaxCable = 45;
        readonly Dictionary<int, int> wireFailed = new Dictionary<int, int>(); // device id -> tick a route was not found

        static bool Transmits(Thing t)
        {
            if (t is Blueprint || t is Frame)
                return (t.def.entityDefToBuild as ThingDef)?.GetCompProperties<CompProperties_Power>()?.transmitsPower ?? false;
            return t.TryGetComp<CompPower>()?.Props?.transmitsPower ?? false;
        }

        static bool NetHasPower(PowerNet net) =>
            net != null && (net.powerComps.Any(p => p is CompPowerPlant) || net.batteryComps.Count > 0);

        // any power plant of hers near home, built or planned (wood, solar, a mod's generator...)
        IntVec3 AnyGeneratorCell()
        {
            var map = pawn?.Map;
            if (map == null) return IntVec3.Invalid;
            var home = HomeCenter();
            foreach (var b in map.listerBuildings.allBuildingsColonist)
                if (b.Spawned && b.Faction == pawn.Faction && b.Position.DistanceTo(home) <= 45f && b.GetComp<CompPowerPlant>() != null) return b.Position;
            foreach (var t in map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame)))
            {
                if (t.Faction != pawn.Faction || t.Position.DistanceTo(home) > 45f) continue;
                var cls = (t.def.entityDefToBuild as ThingDef)?.GetCompProperties<CompProperties_Power>()?.compClass;
                if (cls != null && typeof(CompPowerPlant).IsAssignableFrom(cls)) return t.Position;
            }
            return IntVec3.Invalid;
        }

        bool HasTransmitter(IntVec3 c) =>
            c.GetThingList(pawn.Map).Any(t => t.Faction == pawn.Faction && Transmits(t));

        void WireCare()
        {
            int now = Find.TickManager.TicksGame;
            if (now - wireTick < 1250) return;
            wireTick = now;
            if (dangerActive || !Researched("Electricity") || !CanWork("Construction")) return;
            var map = pawn.Map;
            var conduit = Def("PowerConduit");
            if (map == null || conduit == null) return;

            // a cable is already planned or being built: let her finish that one first
            bool pending = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint)
                .Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
                .Any(t => t.Faction == pawn.Faction && t.def.entityDefToBuild == conduit);
            if (pending) return;

            var mine = map.listerBuildings.allBuildingsColonist.Where(b => b.Faction == pawn.Faction && b.Spawned).ToList();
            if (!mine.Any(b => NetHasPower(b.GetComp<CompPower>()?.PowerNet))) return; // nothing makes or stores power yet

            var cut = mine.Where(b =>
            {
                var pt = b.GetComp<CompPowerTrader>();
                return pt != null && !(pt is CompPowerPlant) && !(pt.Props?.transmitsPower ?? false) && !NetHasPower(pt.PowerNet);
            }).OrderBy(b => b.Position.DistanceTo(HomeCenter())).ToList();

            // a device with no route found is not searched again for a day (the search is not cheap)
            foreach (var dev in cut.Where(d => !wireFailed.TryGetValue(d.thingIDNumber, out int t) || now - t > 60000).Take(3))
            {
                var path = CablePath(dev, conduit);
                if (path == null || path.Count == 0) { wireFailed[dev.thingIDNumber] = now; continue; }
                int placed = 0;
                foreach (var c in path)
                {
                    if (!CanPlace(conduit, c, Rot4.North, null)) continue;
                    try { Place(conduit, c, Rot4.North, null); placed++; } catch { }
                }
                if (placed == 0) continue;
                WriteLog("[power] planned " + placed + " cable(s) to connect the " + dev.LabelShort + " (it had no power)");
                Remember("laid a power cable to the " + dev.LabelShort);
                EnableWork("Construction", "Hauling");
                return; // one cable at a time
            }
        }

        // shortest conduit route from a powered net to within reach of the device, or null
        List<IntVec3> CablePath(Building dev, ThingDef conduit)
        {
            var map = pawn.Map;
            var goal = dev.OccupiedRect();
            var from = new Dictionary<IntVec3, IntVec3>();
            var q = new Queue<IntVec3>();
            foreach (var b in map.listerBuildings.allBuildingsColonist)
            {
                if (b.Faction != pawn.Faction || b == dev) continue;
                var cp = b.GetComp<CompPower>();
                if (cp == null || !(cp.Props?.transmitsPower ?? false) || !NetHasPower(cp.PowerNet)) continue;
                if (b.Position.DistanceTo(dev.Position) > 70f) continue;
                foreach (var c in b.OccupiedRect())
                    if (!from.ContainsKey(c)) { from[c] = IntVec3.Invalid; q.Enqueue(c); }
            }
            if (q.Count == 0) return null;

            IntVec3 end = IntVec3.Invalid;
            int guard = 0;
            bool own = OwnLand(); // on someone else's land (a town) the cable stays inside her home area
            var home = map.areaManager.Home;
            while (q.Count > 0 && guard++ < 5000)
            {
                var c = q.Dequeue();
                if (goal.ClosestCellTo(c).DistanceTo(c) <= 2f) { end = c; break; }
                foreach (var off in GenAdj.CardinalDirections)
                {
                    var n = c + off;
                    if (from.ContainsKey(n) || !n.InBounds(map) || n.Fogged(map) || n.DistanceTo(dev.Position) > 70f) continue;
                    if (!HasTransmitter(n) && (!CanPlace(conduit, n, Rot4.North, null) || (!own && home != null && !home[n]))) continue;
                    from[n] = c; q.Enqueue(n);
                }
            }
            if (!end.IsValid) return null;

            var path = new List<IntVec3>();
            for (var c = end; c.IsValid; c = from[c])
                if (!HasTransmitter(c)) path.Add(c);
            if (path.Count > MaxCable) return null; // too far: better to move the device or build power near it
            path.Reverse();
            return path;
        }
    }
}
