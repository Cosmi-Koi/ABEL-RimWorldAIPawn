using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace AIPawn
{
    // Safety nets for things that were not play-tested much:
    // - a plan the player cancels is not put back again and again (2 days' rest for that kind of thing)
    // - no work she can't do (a pawn incapable of mining is never sent to mine)
    public partial class PawnBrain
    {
        // instant = it appeared at once (a spot): watched while it stands, so the player removing it still counts as a "no"
        struct PlanRecord { public ThingDef def; public IntVec3 cell; public int tick; public int mapId; public bool instant; }
        readonly List<PlanRecord> planned = new List<PlanRecord>();
        readonly Dictionary<ThingDef, int> refusedUntil = new Dictionary<ThingDef, int>();
        int plannedCheckTick = -999999;
        const int RefuseTicks = 2 * 60000;

        void NotePlanned(BuildableDef def, IntVec3 c, bool instant = false)
        {
            if (!(def is ThingDef td) || pawn?.Map == null) return; // floors are left alone
            // walls and doors hold her rooms together: one cancelled wall must not stop every room for days
            if (td.IsDoor || td.passability == Traversability.Impassable) return;
            planned.Add(new PlanRecord { def = td, cell = c, tick = Find.TickManager.TicksGame, mapId = pawn.Map.uniqueID, instant = instant });
            if (planned.Count > 500) planned.RemoveRange(0, planned.Count - 500);
        }

        // no work and nothing to haul (butcher spot, crafting spot...): the game puts these down at once when the player
        // places them, so she does the same instead of leaving a blueprint nobody builds
        static bool BuildsInstantly(BuildableDef def, ThingDef stuff)
        {
            try
            {
                if (!(def is ThingDef td) || td.category != ThingCategory.Building) return false;
                if (td.MadeFromStuff && (stuff == null || td.costStuffCount > 0)) return false;
                if (td.GetStatValueAbstract(StatDefOf.WorkToBuild, stuff) > 0f) return false;
                var cost = td.CostListAdjusted(stuff, false);
                return cost == null || cost.Count == 0;
            }
            catch { return false; }
        }

        void PutDownNow(ThingDef def, IntVec3 c, Rot4 rot, ThingDef stuff)
        {
            var thing = ThingMaker.MakeThing(def, stuff);
            thing.SetFactionDirect(pawn.Faction ?? Faction.OfPlayer);
            GenSpawn.Spawn(thing, c, pawn.Map, rot, WipeMode.VanishOrMoveAside);
        }

        // a blueprint of hers for something that needs no work (left from before this fix): make it real
        void FinishFreeBlueprints(Map map)
        {
            foreach (var bp in map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).OfType<Blueprint_Build>().ToList())
            {
                if (bp.Faction != pawn.Faction || bp.Destroyed) continue;
                var def = bp.def.entityDefToBuild as ThingDef;
                var stuff = bp.EntityToBuildStuff();
                if (def == null || !BuildsInstantly(def, stuff)) continue;
                IntVec3 c = bp.Position; Rot4 rot = bp.Rotation;
                try
                {
                    bp.Destroy(DestroyMode.Vanish);
                    PutDownNow(def, c, rot, stuff);
                    WriteLog("[build] the " + def.label + " needs no work: put it down right away");
                }
                catch (Exception e) { Log.Warning("[AIPawn] finishing a free blueprint: " + e.Message); }
            }
        }

        // the player put one of the same kind close by (moved hers, or placed their own): not a "no"
        bool SameKindNear(ThingDef def, IntVec3 c, Map map)
        {
            foreach (var t in map.listerThings.ThingsOfDef(def))
                if (t.Faction == pawn.Faction && t.Position.InHorDistOf(c, 8f)) return true;
            foreach (var t in map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame)))
                if (t.def.entityDefToBuild == def && t.Faction == pawn.Faction && t.Position.InHorDistOf(c, 8f)) return true;
            return false;
        }

        // she takes back her own plan (moving it somewhere better): that is not the player saying no
        void ForgetPlanned(IntVec3 c) => planned.RemoveAll(p => p.cell == c);

        bool PlayerRefused(BuildableDef def) =>
            def is ThingDef td && refusedUntil.TryGetValue(td, out int until) && Find.TickManager.TicksGame < until;

        void CheckPlanned()
        {
            int now = Find.TickManager.TicksGame;
            if (now - plannedCheckTick < 250) return;
            plannedCheckTick = now;
            var map = pawn?.Map;
            if (map == null) return;
            FinishFreeBlueprints(map);
            for (int i = planned.Count - 1; i >= 0; i--)
            {
                var p = planned[i];
                if (p.mapId != map.uniqueID || now - p.tick > 5 * 60000 || !p.cell.InBounds(map)) { planned.RemoveAt(i); continue; }
                var things = p.cell.GetThingList(map);
                if (things.Any(t => t.def == p.def)) { if (!p.instant) planned.RemoveAt(i); continue; } // built (a spot stays watched)
                if (things.Any(t => (t is Blueprint || t is Frame) && t.def.entityDefToBuild == p.def)) continue; // still waiting
                planned.RemoveAt(i);
                // something else of hers took the spot (a door over a wall plan, a moved plan): not a "no"
                if (things.Any(t => t.Faction == pawn.Faction && (t is Blueprint || t is Frame || t is Building))) continue;
                if (SameKindNear(p.def, p.cell, map)) continue; // moved, or the player put their own close by
                if (dangerActive) continue; // a raid wrecked it: not the player's call
                if (!PlayerRefused(p.def)) WriteLog("[build] the planned " + p.def.label + " was removed: not planning it again for 2 days");
                refusedUntil[p.def] = now + RefuseTicks;
            }
        }

        // would this building plug a way through? Walk the ring of cells around it: if the open cells come in two or more
        // separate stretches, it sits in a gap (a path between walls, a corridor) and people would have to go round.
        // Next to a door is always a no.
        bool BlocksWay(ThingDef def, IntVec3 c, Rot4 rot)
        {
            var map = pawn.Map;
            var ring = GenAdj.OccupiedRect(c, rot, def.size).ExpandedBy(1);
            var loop = new List<IntVec3>();
            for (int x = ring.minX; x <= ring.maxX; x++) loop.Add(new IntVec3(x, 0, ring.maxZ));
            for (int z = ring.maxZ - 1; z >= ring.minZ; z--) loop.Add(new IntVec3(ring.maxX, 0, z));
            for (int x = ring.maxX - 1; x >= ring.minX; x--) loop.Add(new IntVec3(x, 0, ring.minZ));
            for (int z = ring.minZ + 1; z < ring.maxZ; z++) loop.Add(new IntVec3(ring.minX, 0, z));
            bool Open(IntVec3 x)
            {
                if (!x.InBounds(map) || !x.Walkable(map)) return false;
                var e = x.GetEdifice(map);
                if (e != null && e.def.passability != Traversability.Standable) return false;
                foreach (var t in x.GetThingList(map))
                    if ((t is Blueprint || t is Frame) && (t.def.entityDefToBuild as ThingDef)?.passability is Traversability p && p != Traversability.Standable) return false;
                return true;
            }
            foreach (var x in loop)
                if (x.InBounds(map) && (x.GetEdifice(map) is Building_Door || x.GetThingList(map).Any(t => (t is Blueprint || t is Frame) && (t.def.entityDefToBuild as ThingDef)?.IsDoor == true)))
                    return true;
            int stretches = 0; bool prev = Open(loop[loop.Count - 1]);
            foreach (var x in loop) { bool o = Open(x); if (o && !prev) stretches++; prev = o; }
            return stretches >= 2;
        }

        // nothing she builds may stand in front of or beside a door (built, planned or under construction).
        // Doors, walls and things in walls (coolers, vents) and cables under the floor are fine there.
        bool BlocksDoor(ThingDef td, IntVec3 c, Rot4 rot)
        {
            if (td == null || td.category != ThingCategory.Building || td.IsDoor) return false;
            if (td.passability == Traversability.Impassable || td.building?.isEdifice == false) return false;
            var map = pawn.Map;
            foreach (var x in GenAdj.OccupiedRect(c, rot, td.size).ExpandedBy(1))
            {
                if (!x.InBounds(map)) continue;
                if (x.GetEdifice(map) is Building_Door) return true;
                foreach (var t in x.GetThingList(map))
                    if ((t is Blueprint || t is Frame) && (t.def.entityDefToBuild as ThingDef)?.IsDoor == true) return true;
            }
            return false;
        }

        bool CanWork(string workType)
        {
            var w = DefDatabase<WorkTypeDef>.GetNamedSilentFail(workType);
            return w != null && pawn != null && !pawn.WorkTypeIsDisabled(w);
        }
    }
}
