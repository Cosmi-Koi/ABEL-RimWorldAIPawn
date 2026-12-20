using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AIPawn
{
    // What she owns and can use: workbenches, fun things, cooling/heating, power, and the key supplies.
    // Kept short (one or two lines) so the prompt doesn't grow much; rebuilt about every in-game hour.
    public partial class PawnBrain
    {
        string toolsLine = "", powerLine = "";
        int toolsBuiltTick = -999999;
        bool toolsLogged;

        void BuildToolsLines(int now)
        {
            toolsBuiltTick = now;
            toolsLine = ""; powerLine = "";
            var map = pawn.Map;
            if (map == null) return;
            var home = HomeCenter();
            var mine = map.listerBuildings.allBuildingsColonist.Where(b => b.Spawned && b.Position.DistanceTo(home) <= 45f).ToList();

            // the wood generator burned down or was taken apart: plan a new one
            if (powerPlaced && generatorCell.IsValid && generatorCell.InBounds(map))
            {
                bool there = generatorCell.GetThingList(map).Any(t => t.def.defName == "WoodFiredGenerator"
                    || (t.def.entityDefToBuild as ThingDef)?.defName == "WoodFiredGenerator");
                if (!there)
                {
                    // the player moved it or built their own power (any kind): that one is hers now, no second generator
                    var other = AnyGeneratorCell();
                    if (other.IsValid) { generatorCell = other; WriteLog("[power] her planned generator is gone, but there is power at " + other + ": using that one"); }
                    else
                    {
                        powerPlaced = false; generatorCell = IntVec3.Invalid;
                        WriteLog("[power] the wood generator is gone -> she will build a new one");
                    }
                }
            }

            var benches = new List<string>(); var fun = new List<string>(); var climate = new List<string>();
            float made = 0f, stored = 0f, wanted = 0f; int consumers = 0, unpowered = 0, plants = 0; var unpoweredNames = new List<string>();
            var allPowered = new List<string>(); var nets = new HashSet<PowerNet>();
            foreach (var b in mine)
            {
                var bat = b.GetComp<CompPowerBattery>();
                if (bat != null) stored += bat.StoredEnergy;
                string label = b.def.label;
                if (b is Building_WorkTable || b is IBillGiver) benches.Add(label);
                else if (b.def.building?.joyKind != null) fun.Add(label);
                if (b.def.defName.IndexOf("AC", StringComparison.Ordinal) >= 0 || b.def.defName.Contains("Cooler") || b.def.defName.Contains("Heater")
                    || b.def.defName.Contains("Vent") || b.def.defName.Contains("Duct") || b.def.defName.Contains("Compressor"))
                {
                    if (!b.def.defName.Contains("Duct") && !b.def.defName.Contains("Vent") && !b.def.defName.Contains("Conduit")) climate.Add(label);
                }
                var pt = b.GetComp<CompPowerTrader>();
                if (pt == null) continue;
                if (pt is CompPowerPlant) { plants++; made += Mathf.Max(0f, pt.PowerOutput); continue; }
                consumers++;
                wanted += Mathf.Max(0f, pt.Props.PowerConsumption);
                bool on = pt.PowerOn && pt.PowerNet != null;
                if (pt.PowerNet != null) nets.Add(pt.PowerNet);
                allPowered.Add(label + (on ? " on" : " OFF") + (pt.PowerNet == null ? " (not connected)" : ""));
                if (!on) { unpowered++; unpoweredNames.Add(label); }
            }
            // what the grids her things hang on really make and hold (generators may stand further than 45 cells away)
            float netMade = 0f, netStored = 0f;
            foreach (var net in nets)
            {
                foreach (var c in net.powerComps) if (c is CompPowerPlant && c.PowerOutput > 0f) netMade += c.PowerOutput;
                netStored += net.CurrentStoredEnergy();
            }
            if (netMade > made) made = netMade;
            if (netStored > stored) stored = netStored;
            // nothing makes power and no battery holds any: everything electric is really off, whatever the flags say
            if (consumers > 0 && made <= 0f && stored <= 1f && unpowered == 0)
            {
                foreach (var b in mine) { var pt = b.GetComp<CompPowerTrader>(); if (pt != null && !(pt is CompPowerPlant)) unpoweredNames.Add(b.def.label); }
                unpowered = consumers;
            }

            string Group(List<string> xs) => string.Join(", ", xs.GroupBy(x => x).Select(g => g.Count() > 1 ? g.Count() + " " + g.Key + "s" : g.Key));
            var parts = new List<string>();
            if (benches.Count > 0) parts.Add("workbenches: " + Group(benches) + " (work uses them)");
            if (fun.Count > 0) parts.Add("fun: " + Group(fun) + " (relax uses them)");
            if (climate.Count > 0) parts.Add("climate: " + Group(climate));

            // key supplies
            int Count(params string[] defs) => defs.Select(Def).Where(d => d != null).Sum(d => CountOnMap(d));
            int meds = Count("MedicineHerbal", "MedicineIndustrial", "MedicineUltratech");
            int comps = Count("ComponentIndustrial");
            int steel = Count("Steel");
            int cloth = Count("Cloth");
            var supplies = new List<string>();
            supplies.Add("medicine " + (meds == 0 ? "NONE" : meds < 5 ? "a little" : "enough"));
            supplies.Add("components " + (comps == 0 ? "none" : comps < 4 ? "a few" : "some"));
            supplies.Add("steel " + (steel < 50 ? "little" : steel < 200 ? "some" : "plenty"));
            if (cloth > 0) supplies.Add("cloth " + (cloth < 50 ? "a little" : "some"));
            parts.Add("supplies: " + string.Join(", ", supplies));
            toolsLine = "Your things: " + string.Join("; ", parts) + ".";

            if (consumers > 0 && unpowered > 0)
            {
                powerLine = "POWER: " + Group(unpoweredNames.Distinct().ToList()) + " " + (unpowered == 1 ? "has" : "have") + " no power" +
                            (made <= 0f ? " (nothing is making power right now)" : " (not enough power for everything)") +
                            ". Fuel the wood generator with wood (work), or build more power (build_next).";
                if (climate.Count > 0) powerLine += " Without power the cooling is off: that's why home is hot.";
            }

            if (!toolsLogged)
            {
                toolsLogged = true;
                WriteLog("[tools] " + toolsLine + (powerLine.Length > 0 ? " | " + powerLine : " | power ok"));
                WriteLog("[power] " + plants + " generator(s) making " + (int)made + " W, batteries " + (int)stored + " Wd, " + consumers + " device(s) wanting " + (int)wanted + " W: " + string.Join(", ", allPowered.Take(14)));
            }
        }

        // ---------------------------------------------------------------------
        // furniture goes inside her own rooms (out of sun, rain and fire), against a wall, never by a door
        // ---------------------------------------------------------------------
        bool OurRoom(Room room)
        {
            if (room == null || room.PsychologicallyOutdoors || room.CellCount > 150 || room.CellCount < 4) return false;
            try { return room.ContainedAndAdjacentThings.Any(t => t is Building && t.Faction == pawn.Faction); } catch { return false; }
        }

        bool PlaceInside(ThingDef def, ThingDef stuff, out IntVec3 at)
        {
            at = IntVec3.Invalid;
            var map = pawn.Map; var home = HomeCenter();
            var rooms = new HashSet<Room>();
            foreach (var c in GenRadial.RadialCellsAround(home, 30f, true))
            {
                if (!c.InBounds(map)) continue;
                var r = c.GetRoom(map);
                if (r != null && !rooms.Contains(r) && OurRoom(r)) rooms.Add(r);
            }
            float best = float.MinValue; IntVec3 bestC = IntVec3.Invalid; Rot4 bestR = Rot4.North;
            foreach (var room in rooms)
            {
                int free = room.Cells.Count(x => x.Standable(map) && x.GetFirstBuilding(map) == null);
                if (free - def.size.Area < 6) continue; // keep room to walk
                bool bedroom = room.Role == RoomRoleDefOf.Bedroom;
                foreach (var c in room.Cells)
                {
                    if (InRect(c, storeroomOrigin, 0) || InRect(c, freezerOrigin, 0)) continue;
                    foreach (var rot in new[] { Rot4.North, Rot4.East, Rot4.South, Rot4.West })
                    {
                        bool ok = true, byWall = false;
                        foreach (var cell in GenAdj.OccupiedRect(c, rot, def.size))
                        {
                            if (!cell.InBounds(map) || cell.GetRoom(map) != room || !cell.Standable(map) || cell.GetFirstBuilding(map) != null) { ok = false; break; }
                            foreach (var n in GenAdj.CellsAdjacent8Way(new TargetInfo(cell, map)))
                            {
                                if (!n.InBounds(map)) continue;
                                var e = n.GetEdifice(map);
                                if (e is Building_Door) { ok = false; break; }
                                if (e != null && e.def.passability == Traversability.Impassable) byWall = true;
                            }
                            if (!ok) break;
                        }
                        if (!ok) continue;
                        if (def.passability != Traversability.Standable && BlocksWay(def, c, rot)) continue; // keeps the walkways free
                        if (def.hasInteractionCell)
                        {
                            var ic = ThingUtility.InteractionCellWhenAt(def, c, rot, map);
                            if (!ic.InBounds(map) || ic.GetRoom(map) != room || !ic.Standable(map) || ic.GetFirstBuilding(map) != null) continue;
                        }
                        if (!CanPlace(def, c, rot, stuff)) continue;
                        // keep stockpile cells and the standing spots of workbenches free when there is a choice
                        bool onZone = GenAdj.OccupiedRect(c, rot, def.size).Cells.Any(x => x.GetZone(map) != null || !FreeFloor(x, room));
                        float score = (byWall ? 10f : 0f) + (bedroom ? 0f : 5f) - (onZone ? 8f : 0f) - c.DistanceTo(home) * 0.2f;
                        if (score > best) { best = score; bestC = c; bestR = rot; }
                    }
                }
            }
            if (!bestC.IsValid) return false;
            Place(def, bestC, bestR, stuff);
            at = bestC;
            return true;
        }

        // her own furniture that was planned outdoors and not started yet: move the plan inside
        int lastIndoorCheck = -999999;
        void MoveFurnitureInside(int now)
        {
            if (now - lastIndoorCheck < 2500) return;
            lastIndoorCheck = now;
            var map = pawn.Map;
            foreach (var bp in map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).OfType<Blueprint_Build>().ToList())
            {
                if (bp.Faction != pawn.Faction || !(bp.def.entityDefToBuild is ThingDef td)) continue;
                bool furniture = typeof(Building_WorkTable).IsAssignableFrom(td.thingClass) || td.building?.joyKind != null
                                 || td.defName == "HandTailoringBench" || td.defName == "CraftingSpot";
                if (!furniture || bp.Position.DistanceTo(HomeCenter()) > 30f) continue;
                if (OurRoom(bp.Position.GetRoom(map))) continue; // already inside
                var stuff = bp.EntityToBuildStuff();
                ForgetPlanned(bp.Position);
                bp.Destroy(DestroyMode.Cancel);
                if (PlaceInside(td, stuff, out var at)) WriteLog("[build] moved the " + td.label + " plan inside the house");
                else { Place(td, bp.Position, bp.Rotation, stuff); } // no room inside: keep it where it was
            }
        }

        void ToolsSituation(List<string> list)
        {
            int now = Find.TickManager.TicksGame;
            if (now - toolsBuiltTick > 2500) { try { BuildToolsLines(now); } catch (Exception e) { Log.Warning("[AIPawn] tools: " + e.Message); } }
            if (toolsLine.Length > 0) list.Add(toolsLine);
            if (powerLine.Length > 0) list.Add(powerLine);
            try
            {
                var proj = Find.ResearchManager?.GetProject();
                if (proj != null && ResearchBench() != null)
                {
                    string line = "Research: " + proj.label + " is " + (int)(proj.ProgressPercent * 100f) + "% done (research, at the research bench, when things are calm).";
                    var o = Partner();
                    if (o != null && o.story?.traits != null && (o.story.traits.allTraits.Any(tr => tr.def.defName == "TooSmart" || tr.def.defName == "FastLearner")))
                        line += " " + o.LabelShort + " is the clever one and studies there too.";
                    list.Add(line);
                }
            }
            catch { }
        }

        // ---------------------------------------------------------------------
        // research: her own bench, the current project (picked for her if none)
        // ---------------------------------------------------------------------
        Building_ResearchBench ResearchBench()
        {
            return MyBuildings().OfType<Building_ResearchBench>().Where(b => b.Spawned && pawn.CanReach(b, Verse.AI.PathEndMode.InteractionCell, Danger.Some))
                .OrderBy(b => b.Position.DistanceTo(pawn.Position)).FirstOrDefault();
        }

        bool TryResearch()
        {
            var work = DefDatabase<WorkTypeDef>.GetNamedSilentFail("Research");
            if (work != null && pawn.WorkTypeIsDisabled(work)) return false;
            var bench = ResearchBench();
            if (bench == null) return false;
            ResearchIfBench();
            var proj = Find.ResearchManager?.GetProject();
            if (proj == null) return false;
            if (!pawn.CanReserve(bench)) return false; // someone (Douglas) is already at it
            var job = JobMaker.MakeJob(JobDefOf.Research, bench);
            job.expiryInterval = TicksPerHour * 3; // a long study session, then she checks on things again
            job.checkOverrideOnExpire = true;
            if (!Order(job)) return false;
            WriteLog("[research] studying " + proj.label + " (" + (int)(proj.ProgressPercent * 100f) + "%)");
            return true;
        }
    }
}
