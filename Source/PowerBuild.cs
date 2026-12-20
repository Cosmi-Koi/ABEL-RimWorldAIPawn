using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace AIPawn
{
    // More power once she knows how: batteries next to the generator (the lights stay on when the wood runs out
    // or at night) and solar panels in open sky near home. One plan at a time; cables are laid by WireCare.
    public partial class PawnBrain
    {
        int powerBuildTick = -999999;

        static bool IsPlantDef(ThingDef d)
        {
            var cls = d?.GetCompProperties<CompProperties_Power>()?.compClass;
            return cls != null && typeof(CompPowerPlant).IsAssignableFrom(cls);
        }

        static bool IsBatteryDef(ThingDef d)
        {
            var cls = d?.GetCompProperties<CompProperties_Power>()?.compClass;
            return cls != null && typeof(CompPowerBattery).IsAssignableFrom(cls);
        }

        // built, planned or being built, of hers, near home
        int CountMineOrPlanned(Func<ThingDef, bool> what)
        {
            var map = pawn.Map; var home = HomeCenter(); int n = 0;
            foreach (var b in map.listerBuildings.allBuildingsColonist)
                if (b.Faction == pawn.Faction && b.Position.DistanceTo(home) <= 50f && what(b.def)) n++;
            foreach (var t in map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame)))
                if (t.Faction == pawn.Faction && t.Position.DistanceTo(home) <= 50f && t.def.entityDefToBuild is ThingDef td && what(td)) n++;
            return n;
        }

        bool PowerPlanPending()
        {
            var map = pawn.Map;
            return map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
                .Any(t => t.Faction == pawn.Faction && t.def.entityDefToBuild is ThingDef td && (IsPlantDef(td) || IsBatteryDef(td)));
        }

        void PowerBuildCare()
        {
            int now = Find.TickManager.TicksGame;
            if (now - powerBuildTick < 2500) return;
            powerBuildTick = now;
            if (dangerActive || pawn.Map == null || !CanWork("Construction") || !Researched("Electricity")) return;
            if (PowerPlanPending()) return; // the last one is still waiting to be built

            var solar = Def("SolarGenerator");
            var battery = Def("Battery");
            var main = MainNet();
            int solars = CountMineOrPlanned(d => d == solar);
            int batteries = CountMineOrPlanned(IsBatteryDef);

            // what her things ask for, against what her generators give on an average day
            float wanted = 0f, made = 0f;
            foreach (var b in pawn.Map.listerBuildings.allBuildingsColonist)
            {
                if (b.Faction != pawn.Faction || b.Position.DistanceTo(HomeCenter()) > 50f) continue;
                var pt = b.GetComp<CompPowerTrader>();
                if (pt == null) continue;
                if (pt is CompPowerPlant) made += b.def == solar ? 850f : Math.Max(Math.Max(0f, -pt.Props.PowerConsumption), Math.Max(0f, pt.PowerOutput));
                else wanted += Math.Max(0f, pt.Props.PowerConsumption);
            }

            // 1. a battery beside the generator: one, or one per solar panel plus one (at most three)
            if (battery != null && main != null && Researched("Batteries") && batteries < (solars > 0 ? Math.Min(solars + 1, 3) : 1))
            {
                if (PlaceBattery(main, battery)) return;
            }

            // 2. solar: free power in daylight. One as soon as she knows how; more while her things want more than she makes
            if (solar != null && Researched("SolarPanels") && solars < 3 && (solars == 0 || wanted > made))
            {
                PlaceSolar(solar, main);
            }
        }

        bool PlaceBattery(PowerNet main, ThingDef battery)
        {
            var map = pawn.Map;
            // right beside a generator or battery of the main grid, so it joins without a cable
            var anchors = map.listerBuildings.allBuildingsColonist
                .Where(b => b.Faction == pawn.Faction && b.GetComp<CompPower>()?.PowerNet == main && (b.GetComp<CompPowerPlant>() != null || b.GetComp<CompPowerBattery>() != null))
                .OrderBy(b => b.Position.DistanceTo(HomeCenter())).ToList();
            foreach (var a in anchors)
            {
                var ar = a.OccupiedRect();
                foreach (var c in ar.ExpandedBy(2))
                {
                    foreach (var rot in new[] { Rot4.North, Rot4.East })
                    {
                        var r = GenAdj.OccupiedRect(c, rot, battery.size);
                        if (r.Overlaps(ar)) continue;
                        bool touches = r.Cells.Any(x => GenAdj.CardinalDirections.Any(o => ar.Contains(x + o)));
                        if (!touches) continue;
                        if (r.Cells.Any(x => !x.InBounds(map) || x.Fogged(map) || x.GetZone(map) != null || InHutArea(x))) continue;
                        if (!CanPlace(battery, c, rot, null) || BlocksWay(battery, c, rot)) continue;
                        Place(battery, c, rot, null);
                        WriteLog("[power] planned a battery beside the " + a.LabelShort + " (power keeps going when the fuel or the sun runs out)");
                        Remember("planned a battery for the power grid");
                        EnableWork("Construction", "Hauling");
                        return true;
                    }
                }
            }
            // nothing free beside them: anywhere inside, a cable will join it
            if (PlaceInside(battery, null, out var at))
            {
                WriteLog("[power] planned a battery inside the house (a cable will join it to the grid)");
                Remember("planned a battery for the power grid");
                EnableWork("Construction", "Hauling");
                return true;
            }
            return false;
        }

        bool PlaceSolar(ThingDef solar, PowerNet main)
        {
            var map = pawn.Map;
            var home = HomeCenter();
            bool own = OwnLand();
            var homeArea = map.areaManager.Home;
            // cells of the main grid: a panel close to them needs only a short cable
            var gridCells = new List<IntVec3>();
            if (main != null)
                foreach (var b in map.listerBuildings.allBuildingsColonist)
                    if (b.Faction == pawn.Faction && b.GetComp<CompPower>()?.PowerNet == main && (b.GetComp<CompPower>().Props?.transmitsPower ?? false))
                        gridCells.Add(b.Position);
            IntVec3 best = IntVec3.Invalid; float bestScore = float.MaxValue;
            for (int i = 0; i < 300; i++)
            {
                var c = home + new IntVec3(Rand.RangeInclusive(-18, 18), 0, Rand.RangeInclusive(-18, 18));
                float d = c.DistanceTo(home);
                if (d < 5f || d > 18f || !c.InBounds(map)) continue;
                var r = GenAdj.OccupiedRect(c, Rot4.North, solar.size);
                bool ok = true;
                foreach (var x in r.ExpandedBy(1)) // a free strip around it to walk past
                {
                    if (!x.InBounds(map)) { ok = false; break; }
                    bool inside = r.Contains(x);
                    if (inside && (x.Fogged(map) || x.Roofed(map) || !x.Standable(map) || x.GetZone(map) != null || InHutArea(x)
                                   || InRect(x, storeroomOrigin, 0) || InRect(x, freezerOrigin, 0) || (!own && homeArea != null && !homeArea[x])))
                    { ok = false; break; }
                    if (!inside && x.GetEdifice(map) is Building_Door) { ok = false; break; }
                }
                if (!ok || !CanPlace(solar, c, Rot4.North, null) || BlocksWay(solar, c, Rot4.North)) continue;
                float score = gridCells.Count > 0 ? gridCells.Min(g => g.DistanceTo(c)) : d;
                if (score < bestScore) { bestScore = score; best = c; }
            }
            if (!best.IsValid)
            {
                if (Find.TickManager.TicksGame % 60000 < 2500) WriteLog("[power] no open-sky spot for a solar panel near home");
                return false;
            }
            Place(solar, best, Rot4.North, null);
            WriteLog("[power] planned a solar panel near home (" + (int)bestScore + " cells from the grid; needs steel and components)");
            Remember("planned a solar panel: free power in daylight");
            EnableWork("Construction", "Hauling");
            return true;
        }
    }
}
