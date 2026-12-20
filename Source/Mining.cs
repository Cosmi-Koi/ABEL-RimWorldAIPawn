using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AIPawn
{
    // Beyond wood: she digs the ore she is short of (steel, components) wherever she has seen it on her own land,
    // and cuts stone chunks into blocks once she knows stonecutting (walls that don't burn).
    // Never on someone else's settlement map: digging or taking their stone counts as theft there.
    public partial class PawnBrain
    {
        bool OwnLand()
        {
            var f = pawn?.Map?.ParentFaction;
            return f == null || f == pawn.Faction;
        }

        struct OreSpot { public ThingDef rock; public IntVec3 cell; public int count; public float dist; }

        int oreTick = -999999;
        Dictionary<ThingDef, OreSpot> oreCache = new Dictionary<ThingDef, OreSpot>();

        // ore she has seen and can walk up to, nearest first, keyed by what it gives (steel, components, silver...)
        Dictionary<ThingDef, OreSpot> KnownOre()
        {
            int now = Find.TickManager.TicksGame;
            if (now - oreTick < 2500) return oreCache;
            oreTick = now;
            oreCache = new Dictionary<ThingDef, OreSpot>();
            var map = pawn.Map;
            if (map == null) return oreCache;
            foreach (var d in DefDatabase<ThingDef>.AllDefs)
            {
                if (!d.mineable || d.building == null || !d.building.isResourceRock || d.building.mineableThing == null) continue;
                var seen = map.listerThings.ThingsOfDef(d).Where(t => t.Spawned && !t.Position.Fogged(map)).ToList();
                if (seen.Count == 0) continue;
                foreach (var t in seen.OrderBy(t => t.Position.DistanceTo(pawn.Position)).Take(12))
                {
                    if (!pawn.CanReach(t, PathEndMode.Touch, Danger.Some)) continue;
                    var prod = d.building.mineableThing;
                    float dist = t.Position.DistanceTo(pawn.Position);
                    if (!oreCache.TryGetValue(prod, out var had) || dist < had.dist)
                        oreCache[prod] = new OreSpot { rock = d, cell = t.Position, count = seen.Count, dist = dist };
                    break;
                }
            }
            return oreCache;
        }

        bool ShortOfSteel() => CountOnMap(ThingDefOf.Steel) < 100;
        bool ShortOfComponents() => CountOnMap(ThingDefOf.ComponentIndustrial) < 4;

        // the ore worth digging right now, or null
        ThingDef OreWanted()
        {
            if (!OwnLand() || !CanWork("Mining")) return null;
            var ore = KnownOre();
            if (ShortOfComponents() && ore.ContainsKey(ThingDefOf.ComponentIndustrial)) return ThingDefOf.ComponentIndustrial;
            if (ShortOfSteel() && ore.ContainsKey(ThingDefOf.Steel)) return ThingDefOf.Steel;
            return null;
        }

        void OreLines(List<string> list)
        {
            if (!OwnLand()) return;
            var ore = KnownOre();
            if (ore.Count == 0) return;
            var parts = ore.OrderBy(kv => kv.Value.dist).Take(4)
                .Select(kv => kv.Value.rock.label + " (gives " + kv.Key.label + ", " + (int)kv.Value.dist + " cells)");
            var want = OreWanted();
            list.Add("Ore you have seen: " + string.Join(", ", parts) + "." +
                     (want != null ? " You are short of " + want.label + ": mine." : ""));
        }

        bool TryMine(int count)
        {
            var map = pawn.Map;
            if (!OwnLand()) { WriteLog("[mine] this land belongs to someone else: no digging here"); return false; }
            if (!CanWork("Mining")) { WriteLog("[mine] she can't do mining work at all"); return false; }
            var dm = map.designationManager;

            // 1. the ore she is short of (or any valuable ore to sell), one vein at a time
            var ore = KnownOre();
            var want = OreWanted() ?? ore.Where(kv => kv.Key != ThingDefOf.Steel && kv.Key != ThingDefOf.ComponentIndustrial)
                                         .OrderBy(kv => kv.Value.dist).Select(kv => kv.Key).FirstOrDefault();
            if (want != null && ore.TryGetValue(want, out var spot))
            {
                // already being dug: let the work go on
                if (map.listerThings.ThingsOfDef(spot.rock).Any(t => dm.DesignationAt(t.Position, DesignationDefOf.Mine) != null))
                {
                    EnableWork("Mining", "Hauling");
                    return ReleaseToVanilla();
                }
                var vein = new List<IntVec3>();
                var open = new Queue<IntVec3>(); open.Enqueue(spot.cell);
                var seen = new HashSet<IntVec3> { spot.cell };
                while (open.Count > 0 && vein.Count < Math.Max(count, 12))
                {
                    var c = open.Dequeue();
                    if (c.GetEdifice(map)?.def != spot.rock) continue;
                    vein.Add(c);
                    foreach (var off in GenAdj.AdjacentCells)
                    {
                        var n = c + off;
                        if (n.InBounds(map) && !seen.Contains(n) && !n.Fogged(map)) { seen.Add(n); open.Enqueue(n); }
                    }
                }
                foreach (var c in vein)
                    if (dm.DesignationAt(c, DesignationDefOf.Mine) == null) dm.AddDesignation(new Designation(c, DesignationDefOf.Mine));
                EnableWork("Mining", "Hauling");
                WriteLog("[mine] digging " + vein.Count + " " + spot.rock.label + " (gives " + want.label + ") " + (int)spot.dist + " cells away");
                Remember("started digging " + spot.rock.label + " for " + want.label);
                return ReleaseToVanilla();
            }

            // 2. no ore known: plain rock near her (stone chunks become blocks once she knows stonecutting)
            var cells = new List<IntVec3>();
            foreach (var c in GenRadial.RadialCellsAround(pawn.Position, 30f, true))
            {
                if (!c.InBounds(map) || c.Fogged(map)) continue;
                var e = c.GetEdifice(map);
                if (e == null || !e.def.mineable) continue;
                if (dm.DesignationAt(c, DesignationDefOf.Mine) != null) continue;
                cells.Add(c);
            }
            var pick = cells.OrderBy(c => c.DistanceTo(pawn.Position)).Take(count).ToList();
            foreach (var c in pick) dm.AddDesignation(new Designation(c, DesignationDefOf.Mine));
            EnableWork("Mining", "Hauling");
            if (pick.Count == 0) return false;
            WriteLog("[mine] no ore seen yet: digging " + pick.Count + " rock nearby (stone for blocks)");
            return ReleaseToVanilla();
        }

        // ---------------------------------------------------------------------
        // stone chunks -> stone blocks (fireproof walls) once she knows stonecutting
        // ---------------------------------------------------------------------
        void StoneCare()
        {
            if (!OwnLand() || !Researched("Stonecutting") || !CanWork("Crafting")) return;
            var map = pawn.Map; var home = HomeCenter();
            int chunks = map.listerThings.ThingsInGroup(ThingRequestGroup.Chunk)
                .Count(t => t.def.thingCategories != null && t.def.thingCategories.Contains(ThingCategoryDefOf.StoneChunks)
                            && !t.Position.Fogged(map) && t.Position.DistanceTo(home) < 50f);
            if (chunks == 0) return;
            int blocks = DefDatabase<ThingDef>.AllDefs.Where(d => d.IsStuff && d.defName.StartsWith("Blocks")).Sum(d => CountOnMap(d));
            if (blocks >= 300) return;
            var recipe = DefDatabase<RecipeDef>.GetNamedSilentFail("Make_StoneBlocksAny");
            if (recipe == null) return;
            bool haveTable = MyBuildings().Any(b => b is IBillGiver && b.def.AllRecipes != null && b.def.AllRecipes.Contains(recipe));
            if (!haveTable)
            {
                var table = Def("TableStonecutter");
                if (table == null || MyBuildingsOrPlanned(table) || CountOnMap(ThingDefOf.Steel) < 30) return;
                var stuff = StuffFor(table);
                if (PlaceInside(table, stuff, out _))
                {
                    WriteLog("[craft] planned a stonecutter's table: " + chunks + " stone chunks around can become blocks for walls that don't burn");
                    Remember("set up a stonecutter's table to turn rock into blocks");
                    EnableWork("Construction", "Hauling");
                }
                return;
            }
            if (EnsureBill("Make_StoneBlocksAny", 300))
            {
                EnableWork("Crafting", "Hauling");
            }
        }
    }
}
