using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace AIPawn
{
    // Base expansion: power, freezer, heating/cooling, sickness, making clothes,
    // extra storeroom, traps & turret, and a keep-list of things she must never sell.
    public partial class PawnBrain
    {
        // ---------------------------------------------------------------------
        // fire discipline: never shoot through townsfolk, never shoot people who are running away
        // ---------------------------------------------------------------------
        static bool Retreating(Pawn p)
        {
            try
            {
                if (p.MentalStateDef == MentalStateDefOf.PanicFlee) return true;
                var toil = p.GetLord()?.CurLordToil;
                if (toil is LordToil_ExitMap || toil is LordToil_PanicFlee) return true;
                var duty = p.mindState?.duty?.def?.defName;
                return duty != null && duty.StartsWith("ExitMap");
            }
            catch { return false; }
        }

        int lastHoldFireLog = -999999;
        bool shootRunaways;

        static float EnemyRange(Pawn e)
        {
            try { return e.equipment?.PrimaryEq?.PrimaryVerb?.verbProps?.range ?? 0f; } catch { return 0f; }
        }

        // flamethrower, incendiary launcher, molotovs...
        static bool Incendiary(Pawn e)
        {
            try
            {
                var w = e.equipment?.Primary?.def;
                if (w == null) return false;
                string n = (w.defName + " " + w.label).ToLowerInvariant();
                if (n.Contains("flame") || n.Contains("incendiar") || n.Contains("molotov") || n.Contains("napalm")) return true;
                var dmg = w.Verbs?.FirstOrDefault()?.defaultProjectile?.projectile?.damageDef;
                return dmg == DamageDefOf.Flame;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------------
        // fire at home: drop everything and beat it out (no model needed, fires spread fast)
        // ---------------------------------------------------------------------
        int lastFireLog = -999999;

        List<Thing> FiresAtHome()
        {
            var map = pawn.Map;
            var home = HomeCenter();
            var mine = MyBuildings().ToList();
            return map.listerThings.ThingsOfDef(ThingDefOf.Fire)
                .Where(f => f.Spawned && !f.Position.Fogged(map) &&
                            (f.Position.DistanceTo(home) <= 20f || mine.Any(b => b.Position.DistanceTo(f.Position) <= 4f)))
                .ToList();
        }

        // grass, bushes and trees hugging the walls carry fire into the house: keep a bare strip around her buildings
        void FireBreak()
        {
            var map = pawn.Map;
            var cells = new HashSet<IntVec3>();
            foreach (var b in MyBuildings())
            {
                if (!(b.def.building?.isEdifice ?? false) && !(b is Building_Door)) continue;
                foreach (var c in GenRadial.RadialCellsAround(b.Position, 2.5f, true))
                    if (c.InBounds(map)) cells.Add(c);
            }
            int n = 0;
            foreach (var c in cells)
            {
                if (c.GetZone(map) is Zone_Growing) continue; // her crops stay
                var plant = c.GetPlant(map);
                if (plant == null || plant.def.plant == null || !plant.def.plant.IsTree && plant.def.plant.harvestedThingDef != null && plant.HarvestableNow) continue;
                if (map.designationManager.DesignationOn(plant, DesignationDefOf.CutPlant) != null) continue;
                map.designationManager.AddDesignation(new Designation(plant, DesignationDefOf.CutPlant));
                n++;
            }
            if (n > 0)
            {
                EnableWork("PlantCutting");
                WriteLog("[fire] clearing " + n + " plants around the buildings so fire can't creep in");
            }
        }

        int lastHelperLog = -999999;

        // everyone friendly nearby (townsfolk, visitors, other colonists) grabs a fire too
        // returns how many others are beating the fire now (0 = she is on her own)
        int CallFireHelpers(List<Thing> fires, int now)
        {
            var map = pawn.Map;
            Vector3 center = Vector3.zero;
            foreach (var f in fires) center += f.Position.ToVector3Shifted();
            var c = (center / fires.Count).ToIntVec3();
            var helpers = map.mapPawns.AllPawnsSpawned.Where(p =>
                    p != pawn && p.RaceProps.Humanlike && !p.Dead && !p.Downed && !p.InMentalState && !p.Drafted
                    && p.Faction != null && !p.HostileTo(pawn) && !p.IsPrisoner && RestUtility.Awake(p)
                    && !p.WorkTagIsDisabled(WorkTags.Firefighting) && (p.health?.summaryHealth?.SummaryHealthPercent ?? 0f) > 0.6f
                    && p.Position.DistanceTo(c) <= 40f && p.CurJobDef != JobDefOf.BeatFire)
                .OrderBy(p => p.Position.DistanceTo(c)).Take(8).ToList();
            int n = 0;
            foreach (var h in helpers)
            {
                var f = fires.OrderBy(x => x.Position.DistanceTo(h.Position)).First();
                if (!h.CanReach(f, PathEndMode.Touch, Danger.Some)) continue;
                try
                {
                    h.jobs.StartJob(JobMaker.MakeJob(JobDefOf.BeatFire, f), JobCondition.InterruptForced, null, false, true);
                    n++;
                }
                catch { }
            }
            if (n > 0 && now - lastHelperLog > 1200)
            {
                lastHelperLog = now;
                WriteLog("[fire] " + n + " neighbours came running to help beat the fire");
            }
            return map.mapPawns.AllPawnsSpawned.Count(p => p != pawn && !p.Dead && p.CurJobDef == JobDefOf.BeatFire);
        }

        void FireWatch(int now)
        {
            try
            {
                var fires = FiresAtHome();
                if (fires.Count == 0) return;
                var map = pawn.Map;
                int helping = dangerActive ? 0 : CallFireHelpers(fires, now);
                if (pawn.Downed || pawn.Drafted || pawn.InMentalState || dangerActive) return;
                // carrying someone (or tending them): finish that, the neighbours are on the fire
                if (pawn.CurJobDef == JobDefOf.Rescue || pawn.CurJobDef == JobDefOf.TendPatient || pawn.carryTracker?.CarriedThing is Pawn) return;
                // her lover is lying on the ground: carry him out first, then the fire
                var lover = Partner();
                if (lover != null && lover.Downed && !lover.InBed()) return;
                // already hurt, or the blaze is huge: leave it to the neighbours, she'd only collect more burns.
                // Nobody else here: her home burns unless she goes, so she only stays back when it would really be too much.
                bool stayBack = helping > 0
                    ? HealthPct() < 0.75f || fires.Count > 20
                    : HealthPct() < 0.45f || fires.Count > 60 || (pawn.health?.hediffSet?.BleedRateTotal ?? 0f) > 0.3f;
                if (stayBack)
                {
                    if (pawn.CurJob?.def == JobDefOf.BeatFire) Order(JobMaker.MakeJob(JobDefOf.Wait, 120));
                    if (now - lastFireLog > 1200)
                    {
                        lastFireLog = now;
                        string why = fires.Count > 20 ? "blaze too big (" + fires.Count + " fires)" : "too hurt";
                        WriteLog("[fire] " + why + " -> staying back, " + (helping > 0 ? helping + " others are on it" : "nobody else is here: letting it burn"));
                    }
                    return;
                }
                if (helping == 0 && HealthPct() < 0.75f && now - lastFireLog > 1200)
                {
                    lastFireLog = now;
                    WriteLog("[fire] hurt, but nobody else is here: fighting the fire anyway (" + fires.Count + " fires)");
                }
                EnableWork("Firefighter");
                foreach (var f in fires) map.areaManager.Home[f.Position] = true; // vanilla only fights fires inside the home area
                var cur = pawn.CurJob;
                if (cur?.def == JobDefOf.BeatFire) return;
                var target = fires.OrderBy(f => f.Position.DistanceTo(pawn.Position)).First();
                if (!pawn.CanReach(target, PathEndMode.Touch, Danger.Deadly)) return;
                var job = JobMaker.MakeJob(JobDefOf.BeatFire, target);
                if (Order(job) && now - lastFireLog > 1200)
                {
                    lastFireLog = now;
                    WriteLog("[fire] " + fires.Count + " fire(s) at home -> beating them out");
                    Remember("fire broke out at my place, had to beat it out");
                }
            }
            catch { }
        }

        // direction straight away from the enemies, the closest ones counting most
        Vector3 AwayDir(List<Pawn> enemies)
        {
            Vector3 me = pawn.Position.ToVector3Shifted(), sum = Vector3.zero;
            foreach (var e in enemies)
            {
                Vector3 d = me - e.Position.ToVector3Shifted(); d.y = 0f;
                float m = Mathf.Max(1f, d.magnitude);
                sum += d / (m * m); // unit direction weighted by 1/distance
            }
            sum.y = 0f;
            return sum.sqrMagnitude < 0.0001f ? Vector3.zero : sum.normalized;
        }

        // is this move heading away from them, and does the straight path keep clear of every enemy?
        bool SafeRetreatCell(IntVec3 to, List<Pawn> enemies, Vector3 away, float minDot, float clearance)
        {
            Vector3 a = pawn.Position.ToVector3Shifted(), b = to.ToVector3Shifted();
            Vector3 ab = b - a; ab.y = 0f;
            if (ab.sqrMagnitude < 0.01f) return false;
            if (away != Vector3.zero && Vector3.Dot(ab.normalized, away) < minDot) return false;
            float len2 = ab.sqrMagnitude;
            foreach (var e in enemies)
            {
                Vector3 ap = e.Position.ToVector3Shifted() - a; ap.y = 0f;
                float t = Mathf.Clamp01(Vector3.Dot(ap, ab) / len2);
                Vector3 off = ap - ab * t;
                if (off.magnitude < clearance && t > 0.05f) return false; // she'd run right past (or into) them
            }
            return true;
        }

        List<Pawn> Runaways(Map map, float range) =>
            map.mapPawns.AllPawnsSpawned.Where(p => p != pawn && !p.Dead && !p.Downed && p.HostileTo(pawn) && Retreating(p)
                                                  && p.Position.DistanceTo(pawn.Position) <= range).ToList();

        // a non-hostile person or animal standing near the target or in the line between her and the target
        bool FriendlyInLine(Pawn target) => FriendlyInLine(target, pawn.Position);

        bool FriendlyInLine(Pawn target, IntVec3 from)
        {
            var map = pawn.Map;
            Vector3 a = from.ToVector3Shifted(), b = target.Position.ToVector3Shifted();
            Vector3 ab = b - a; ab.y = 0f;
            float len2 = Mathf.Max(0.01f, ab.sqrMagnitude);
            foreach (var p in map.mapPawns.AllPawnsSpawned)
            {
                // people lying on the ground are almost never hit: they don't block her shots
                if (p == pawn || p == target || p.Dead || p.Downed || p.HostileTo(pawn)) continue;
                if (!p.RaceProps.Humanlike && p.Faction == null) continue; // wild animals don't matter
                if (p.Position.DistanceTo(target.Position) <= 1.5f) return true;
                Vector3 ap = p.Position.ToVector3Shifted() - a; ap.y = 0f;
                float t = Vector3.Dot(ap, ab) / len2;
                if (t <= 0.05f || t >= 1f) continue;
                if (p.Position.DistanceTo(from) < 2f) continue; // standing right beside her: shots pass
                Vector3 closest = a + ab * t;
                Vector3 off = p.Position.ToVector3Shifted() - closest; off.y = 0f;
                if (off.magnitude <= 1.0f) return true;
            }
            return false;
        }

        void FireControl(int now)
        {
            if (pawn.drafter == null || !pawn.Drafted || !weDrafted || pawn.Downed) return;
            try
            {
                var map = pawn.Map;
                float range = WeaponRange();
                if (range < 3f) { pawn.drafter.FireAtWill = true; return; } // melee: nothing to aim
                // self-defense: she's shooting someone who is right on top of her, don't interrupt that
                var cur0 = pawn.CurJob;
                if (cur0?.def == JobDefOf.AttackStatic && cur0.targetA.Thing is Pawn close && close.Position.DistanceTo(pawn.Position) < 7f) return;
                var pool = Enemies(map, range);
                if (shootRunaways) pool.AddRange(Runaways(map, range));
                if (pool.Count == 0 && Enemies(map, 90f).Count == 0 && (!shootRunaways || Runaways(map, 90f).Count == 0))
                {
                    // everyone is gone: put the gun down
                    shootRunaways = false;
                    pawn.drafter.Drafted = false; weDrafted = false; pawn.drafter.FireAtWill = true;
                    return;
                }
                var targets = pool.Where(e => GenSight.LineOfSight(pawn.Position, e.Position, map, true))
                                  .OrderBy(e => e.Position.DistanceTo(pawn.Position)).ToList();
                if (targets.Count == 0) { pawn.drafter.FireAtWill = false; return; } // runaways she chose to spare, or nobody in sight
                var job = pawn.CurJob;
                if (!FriendlyInLine(targets[0]))
                {
                    pawn.drafter.FireAtWill = true;
                    return;
                }
                // the closest one has townsfolk around it: hold auto-fire, pick a clear shot by hand
                pawn.drafter.FireAtWill = false;
                var clear = targets.FirstOrDefault(e => !FriendlyInLine(e));
                if (job?.def == JobDefOf.AttackStatic && job.targetA.Thing is Pawn cur && FriendlyInLine(cur))
                    Order(JobMaker.MakeJob(JobDefOf.Wait_Combat)); // stop the burst that's about to hit a friend
                if (clear != null && !(job?.def == JobDefOf.AttackStatic && job.targetA.Thing == clear))
                {
                    var atk = JobMaker.MakeJob(JobDefOf.AttackStatic, clear);
                    atk.expiryInterval = 300;
                    Order(atk);
                }
                if (now - lastHoldFireLog > 2500)
                {
                    lastHoldFireLog = now;
                    WriteLog("[combat] townsfolk in the line of fire -> holding fire" + (clear != null ? ", shooting " + clear.LabelShort + " instead" : ""));
                }
            }
            catch { }
        }
        bool storeroomPlaced, storeroomZoneMade, trapsPlaced, powerPlaced, freezerPlaced, freezerZoneMade, turretPlaced;
        int roomTries;
        IntVec3 storeroomOrigin = IntVec3.Invalid, freezerOrigin = IntVec3.Invalid, generatorCell = IntVec3.Invalid;

        void ExposeExpansion()
        {
            Scribe_Values.Look(ref storeroomPlaced, "storeroomPlaced", false);
            Scribe_Values.Look(ref storeroomZoneMade, "storeroomZoneMade", false);
            Scribe_Values.Look(ref trapsPlaced, "trapsPlaced", false);
            Scribe_Values.Look(ref powerPlaced, "powerPlaced", false);
            Scribe_Values.Look(ref freezerPlaced, "freezerPlaced", false);
            Scribe_Values.Look(ref freezerZoneMade, "freezerZoneMade", false);
            Scribe_Values.Look(ref turretPlaced, "turretPlaced", false);
            Scribe_Values.Look(ref joyPlaced, "joyPlaced", false);
            Scribe_Values.Look(ref roomTries, "roomTries", 0);
            Scribe_Values.Look(ref storeroomOrigin, "storeroomOrigin", IntVec3.Invalid);
            Scribe_Values.Look(ref freezerOrigin, "freezerOrigin", IntVec3.Invalid);
            Scribe_Values.Look(ref generatorCell, "generatorCell", IntVec3.Invalid);
            Scribe_Values.Look(ref fuelPaused, "fuelPaused", false);
            ExposePlayerTalk();
            Scribe_Collections.Look(ref ventedDoors, "ventedDoors", LookMode.Value);
            if (ventedDoors == null) ventedDoors = new List<IntVec3>();
        }

        static bool Researched(string defName) => DefDatabase<ResearchProjectDef>.GetNamedSilentFail(defName)?.IsFinished ?? false;
        static ThingDef Def(string n) => DefDatabase<ThingDef>.GetNamedSilentFail(n);

        // ---------------------------------------------------------------------
        // keep-list: Mods/RimWorldAIPawn/keep_items.txt, one word per line (defName or label), never sold
        // ---------------------------------------------------------------------
        static List<string> keepWords;
        static DateTime keepRead = DateTime.MinValue;

        static bool OnKeepList(ThingDef d)
        {
            try
            {
                if ((DateTime.Now - keepRead).TotalSeconds > 30)
                {
                    keepRead = DateTime.Now;
                    var path = Path.Combine(AIPawnMod.RootDir, "keep_items.txt");
                    keepWords = File.Exists(path)
                        ? File.ReadAllLines(path).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#")).Select(l => l.ToLowerInvariant()).ToList()
                        : new List<string>();
                }
                if (keepWords == null || keepWords.Count == 0 || d == null) return false;
                string n = (d.defName + " " + d.label).ToLowerInvariant();
                return keepWords.Any(w => n.Contains(w));
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------------
        // rooms
        // ---------------------------------------------------------------------
        static bool InRect(IntVec3 c, IntVec3 o, int margin) =>
            o.IsValid && c.x >= o.x - margin && c.x <= o.x + 4 + margin && c.z >= o.z - margin && c.z <= o.z + 4 + margin;

        bool RoomFits(IntVec3 o)
        {
            var map = pawn.Map;
            var wood = ThingDefOf.WoodLog;
            for (int x = 0; x < 5; x++)
                for (int z = 0; z < 5; z++)
                {
                    var c = o + new IntVec3(x, 0, z);
                    if (!c.InBounds(map) || !c.Standable(map) || c.Fogged(map) || c.GetEdifice(map) != null) return false;
                    if (map.zoneManager.ZoneAt(c) != null || InHutArea(c) || InRect(c, storeroomOrigin, 1) || InRect(c, freezerOrigin, 1)) return false;
                    if (c.GetThingList(map).Any(t => t is Blueprint || t is Frame)) return false;
                    if ((x == 0 || x == 4 || z == 0 || z == 4) && !CanPlace(ThingDefOf.Wall, c, Rot4.North, wood)) return false;
                }
            return pawn.CanReach(o + new IntVec3(2, 0, 2), PathEndMode.OnCell, Danger.Some);
        }

        IntVec3 FindRoomSpot(Func<IntVec3, bool> extra, int radius)
        {
            var center = hutOrigin.IsValid ? hutOrigin + new IntVec3(2, 0, 2) : HomeCenter();
            for (int i = 0; i < 250; i++)
            {
                var o = center + new IntVec3(Rand.RangeInclusive(-radius, radius), 0, Rand.RangeInclusive(-radius, radius));
                if ((extra == null || extra(o)) && RoomFits(o)) return o;
            }
            return IntVec3.Invalid;
        }

        // 5x5 wooden room, 3x3 inside. Door in the south wall (doorSouth) or the north wall. 'skip' = a wall cell left for something else.
        // stone blocks don't burn: use them for walls when she has enough, otherwise wood
        ThingDef WallStuff(int need)
        {
            var map = pawn.Map;
            var best = DefDatabase<ThingDef>.AllDefs
                .Where(d => d.IsStuff && d.defName.StartsWith("Blocks"))
                .Select(d => (d, n: map.listerThings.ThingsOfDef(d).Where(t => !t.IsForbidden(pawn) && !t.Position.Fogged(map)).Sum(t => t.stackCount)))
                .Where(x => x.n >= need).OrderByDescending(x => x.n).FirstOrDefault();
            return best.d ?? ThingDefOf.WoodLog;
        }

        void PlaceRoom(IntVec3 o, bool doorSouth, IntVec3 skip)
        {
            var wood = WallStuff(16 * 5 + 25);
            var door = o + new IntVec3(2, 0, doorSouth ? 0 : 4);
            for (int x = 0; x < 5; x++)
                for (int z = 0; z < 5; z++)
                {
                    if (!(x == 0 || x == 4 || z == 0 || z == 4)) continue;
                    var c = o + new IntVec3(x, 0, z);
                    if (c == door || c == skip) continue;
                    Place(ThingDefOf.Wall, c, Rot4.North, wood);
                }
            Place(ThingDefOf.Door, door, Rot4.North, wood);
        }

        Room FinishedRoom(IntVec3 o)
        {
            if (!o.IsValid) return null;
            var map = pawn.Map;
            // every wall, door (and cooler) around it must actually be built, not just planned
            for (int x = 0; x < 5; x++)
                for (int z = 0; z < 5; z++)
                {
                    if (!(x == 0 || x == 4 || z == 0 || z == 4)) continue;
                    var e = (o + new IntVec3(x, 0, z)).GetEdifice(map);
                    if (e == null || e is Frame) return null;
                }
            var room = (o + new IntVec3(2, 0, 2)).GetRoom(map);
            if (room == null || room.PsychologicallyOutdoors || room.TouchesMapEdge || room.CellCount > 12) return null;
            return room;
        }

        // inside cells of a finished room, minus the cell just inside the door
        List<IntVec3> InnerCells(IntVec3 o)
        {
            var map = pawn.Map;
            var list = new List<IntVec3>();
            for (int x = 1; x <= 3; x++)
                for (int z = 1; z <= 3; z++)
                {
                    var c = o + new IntVec3(x, 0, z);
                    if (!c.Standable(map) || c.GetEdifice(map) != null) continue;
                    if (GenAdj.CardinalDirections.Any(off => (c + off).InBounds(map) && (c + off).GetDoor(map) != null)) continue;
                    list.Add(c);
                }
            return list;
        }

        Zone_Stockpile MakeZone(List<IntVec3> cells)
        {
            var map = pawn.Map;
            var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
            map.zoneManager.RegisterZone(zone);
            foreach (var c in cells) if (c.GetZone(map) == null) zone.AddCell(c);
            return zone;
        }

        bool TryBuildStoreroom()
        {
            if (storeroomPlaced) return false;
            var o = FindRoomSpot(null, 14);
            if (!o.IsValid)
            {
                if (++roomTries >= 3) { storeroomPlaced = true; WriteLog("[build] no space for a storeroom near home"); }
                return false;
            }
            PlaceRoom(o, true, IntVec3.Invalid);
            storeroomOrigin = o; storeroomPlaced = true;
            Remember("planned a storeroom next to my hut");
            WriteLog("[build] planned a 5x5 storeroom (gear and materials go inside)");
            if (pawn.Map.listerThings.ThingsOfDef(ThingDefOf.WoodLog).Sum(t => t.stackCount) < 120) TryChopWood(8);
            EnableWork("Construction", "Hauling", "PlantCutting");
            return ReleaseToVanilla();
        }

        // ---------------------------------------------------------------------
        // power & freezer
        // ---------------------------------------------------------------------
        bool TryBuildGenerator()
        {
            if (powerPlaced || !Researched("Electricity")) return false;
            var gen = Def("WoodFiredGenerator");
            if (gen == null) { powerPlaced = true; return false; }
            var map = pawn.Map;
            var existing = AnyGeneratorCell(); // any generator already standing or planned (the player's own, solar...) is enough
            if (existing.IsValid) { generatorCell = existing; powerPlaced = true; return false; }
            var anchor = hutOrigin.IsValid ? hutOrigin + new IntVec3(2, 0, 2) : HomeCenter();
            for (int i = 0; i < 200; i++)
            {
                var c = anchor + new IntVec3(Rand.RangeInclusive(-6, 6), 0, Rand.RangeInclusive(-6, 6));
                float d = c.DistanceTo(anchor);
                if (d < 4f || d > (i < 120 ? 5.5f : 9f)) continue; // just outside the hut (further out is fine too: she lays cables now)
                if (BlocksWay(gen, c, Rot4.North)) continue; // never in a walkway or next to a door
                bool ok = true;
                foreach (var cell in GenAdj.OccupiedRect(c, Rot4.North, gen.size))
                    if (!cell.InBounds(map) || !cell.Standable(map) || cell.GetEdifice(map) != null || InHutArea(cell) || map.zoneManager.ZoneAt(cell) != null
                        || InRect(cell, storeroomOrigin, 0) || InRect(cell, freezerOrigin, 0)) { ok = false; break; }
                if (!ok || !CanPlace(gen, c, Rot4.North, null)) continue;
                Place(gen, c, Rot4.North, null);
                generatorCell = c; powerPlaced = true;
                Remember("planned a wood generator for power");
                WriteLog("[power] planned a wood-fired generator next to the hut (needs steel and components)");
                EnableWork("Construction", "Hauling");
                return ReleaseToVanilla();
            }
            return false;
        }

        bool TryBuildFreezer()
        {
            if (freezerPlaced || !Researched("AirConditioning") || !generatorCell.IsValid) return false;
            var cooler = Def("Cooler");
            if (cooler == null) { freezerPlaced = true; return false; }
            // the cooler's cold side must face into the room, and it must sit within reach of the generator's power
            foreach (bool doorSouth in new[] { true, false })
            {
                var coolerOff = new IntVec3(2, 0, doorSouth ? 4 : 0);
                var rot = doorSouth ? Rot4.North : Rot4.South;
                var o = FindRoomSpot(oo => (oo + coolerOff).DistanceTo(generatorCell) <= 5.5f, 12);
                if (!o.IsValid || !CanPlace(cooler, o + coolerOff, rot, null)) continue;
                PlaceRoom(o, doorSouth, o + coolerOff);
                Place(cooler, o + coolerOff, rot, null);
                freezerOrigin = o; freezerPlaced = true;
                Remember("planned a freezer room so meat stops rotting");
                WriteLog("[power] planned a freezer room with a cooler");
                EnableWork("Construction", "Hauling");
                return ReleaseToVanilla();
            }
            if (++roomTries >= 6) { freezerPlaced = true; WriteLog("[power] no space for a freezer near the generator"); }
            return false;
        }

        bool TryBuildTurret()
        {
            if (turretPlaced || !Researched("GunTurrets") || !generatorCell.IsValid || !hutOrigin.IsValid) return false;
            var tur = Def("Turret_MiniTurret");
            if (tur == null) { turretPlaced = true; return false; }
            var stuff = StuffFor(tur);
            foreach (var off in new[] { new IntVec3(-1, 0, -2), new IntVec3(5, 0, -2), new IntVec3(-2, 0, 1), new IntVec3(6, 0, 1), new IntVec3(-1, 0, -1), new IntVec3(5, 0, -1) })
            {
                var c = hutOrigin + off;
                if (!c.InBounds(pawn.Map) || c.DistanceTo(generatorCell) > 5.5f || !CanPlace(tur, c, Rot4.North, stuff)) continue;
                Place(tur, c, Rot4.North, stuff);
                turretPlaced = true;
                Remember("planned a mini-turret by the door");
                WriteLog("[defense] planned a mini-turret near the hut");
                EnableWork("Construction", "Hauling");
                return ReleaseToVanilla();
            }
            turretPlaced = true;
            return false;
        }

        bool TryBuildTraps()
        {
            if (trapsPlaced || !hutOrigin.IsValid) return false;
            var trap = Def("TrapSpike");
            if (trap == null) { trapsPlaced = true; return false; }
            var stuff = StuffFor(trap);
            int n = 0;
            foreach (int x in new[] { -1, 0, 4, 5 }) // the middle stays free: that's her own way out
            {
                var c = hutOrigin + new IntVec3(x, 0, -6);
                if (!c.InBounds(pawn.Map) || !CanPlace(trap, c, Rot4.North, stuff)) continue;
                try { Place(trap, c, Rot4.North, stuff); n++; } catch { }
            }
            trapsPlaced = true;
            if (n == 0) return false;
            Remember("set " + n + " spike traps in front of my hut");
            WriteLog("[defense] planned " + n + " spike traps beyond the sandbags");
            EnableWork("Construction", "Hauling");
            return ReleaseToVanilla();
        }

        bool ExpansionPending() =>
            !joyPlaced || !storeroomPlaced || !trapsPlaced
            || (!powerPlaced && Researched("Electricity"))
            || (!freezerPlaced && powerPlaced && Researched("AirConditioning"))
            || (!turretPlaced && powerPlaced && Researched("GunTurrets"));

        // next step after hut, campfire, lamp and sandbags
        bool TryExpandBase() =>
            TryBuildJoy() || TryBuildGenerator() || TryBuildFreezer() || TryBuildStoreroom() || TryBuildTraps() || TryBuildTurret();

        bool joyPlaced;

        // something to do for fun: a horseshoes pin needs no research and almost no wood
        bool TryBuildJoy()
        {
            if (joyPlaced || !hutOrigin.IsValid) return false;
            var pin = Def("HorseshoesPin");
            if (pin == null || MyBuildingsOrPlanned(pin)) { joyPlaced = true; return false; }
            var stuff = StuffFor(pin);
            if (PlaceInside(pin, stuff, out _))
            {
                joyPlaced = true;
                Remember("set up a horseshoes pin inside the house, something to do for fun");
                WriteLog("[build] planned a horseshoes pin inside the house (fun when bored)");
                EnableWork("Construction", "Hauling");
                return ReleaseToVanilla();
            }
            foreach (var off in new[] { new IntVec3(8, 0, 2), new IntVec3(-4, 0, 2), new IntVec3(2, 0, 8), new IntVec3(8, 0, 5), new IntVec3(-4, 0, 5) })
            {
                var c = hutOrigin + off;
                if (!GoodCell(c) || InHutArea(c) || c.GetZone(pawn.Map) != null || !CanPlace(pin, c, Rot4.North, stuff)) continue;
                Place(pin, c, Rot4.North, stuff);
                joyPlaced = true;
                Remember("set up a horseshoes pin by the hut, something to do for fun");
                WriteLog("[build] planned a horseshoes pin next to the hut (fun when bored)");
                EnableWork("Construction", "Hauling");
                return ReleaseToVanilla();
            }
            joyPlaced = true;
            return false;
        }

        // ---------------------------------------------------------------------
        // runs every ~half hour (no model needed)
        // ---------------------------------------------------------------------
        void ExpansionTick()
        {
            try { MoveFurnitureInside(Find.TickManager.TicksGame); } catch (Exception e) { Log.Warning("[AIPawn] indoor furniture: " + e.Message); }
            try { ZoneCare(); } catch (Exception e) { Log.Warning("[AIPawn] zones: " + e.Message); }
            try { CorpseCare(); } catch (Exception e) { Log.Warning("[AIPawn] corpses: " + e.Message); }
            try { StoneCare(); } catch (Exception e) { Log.Warning("[AIPawn] stone: " + e.Message); }
            try { WireCare(); } catch (Exception e) { Log.Warning("[AIPawn] wiring: " + e.Message); }
            try { CheckPlanned(); } catch (Exception e) { Log.Warning("[AIPawn] plans: " + e.Message); }
            try { PowerBuildCare(); } catch (Exception e) { Log.Warning("[AIPawn] solar/battery: " + e.Message); }
            try { AmmoCare(); } catch (Exception e) { Log.Warning("[AIPawn] ammo: " + e.Message); }
            try { var pm = pawn.Map?.ParentFaction; if (pm == null || pm == pawn.Faction) UnforbidMedicine(); } catch { } // her own map: found medicine is hers
            try
            {
                var map = pawn.Map;
                // storeroom finished -> everything that is not food goes inside
                if (storeroomPlaced && !storeroomZoneMade && FinishedRoom(storeroomOrigin) != null)
                {
                    var cells = InnerCells(storeroomOrigin);
                    if (cells.Count >= 4)
                    {
                        var z = MakeZone(cells);
                        z.settings.filter.SetAllow(ThingCategoryDefOf.Foods, false);
                        z.settings.filter.SetAllow(ThingCategoryDefOf.Corpses, false);
                        z.settings.Priority = StoragePriority.Preferred;
                        storeroomZoneMade = true;
                        WriteLog("[storage] storeroom ready: gear and materials are kept inside");
                    }
                }
                // freezer finished -> food goes there first, and the cooler is set below freezing
                if (freezerPlaced && FinishedRoom(freezerOrigin) != null)
                {
                    foreach (var b in MyBuildings())
                    {
                        if (b.def.defName != "Cooler" || !InRect(b.Position, freezerOrigin, 0)) continue;
                        var tc = b.TryGetComp<CompTempControl>();
                        if (tc != null && tc.targetTemperature > -5f) tc.targetTemperature = -8f;
                    }
                    if (!freezerZoneMade)
                    {
                        var cells = InnerCells(freezerOrigin);
                        if (cells.Count >= 4)
                        {
                            var z = MakeZone(cells);
                            z.settings.filter.SetDisallowAll();
                            z.settings.filter.SetAllow(ThingCategoryDefOf.Foods, true);
                            var rotten = DefDatabase<SpecialThingFilterDef>.GetNamedSilentFail("AllowRotten");
                            if (rotten != null) z.settings.filter.SetAllow(rotten, false);
                            z.settings.Priority = StoragePriority.Critical;
                            freezerZoneMade = true;
                            WriteLog("[power] freezer ready: food is stored in the cold now");
                            Remember("my freezer is ready, no more rotten meat");
                        }
                    }
                }
                ClimateCare();
                HeatCare();
                UseStorageFurniture();
                FireBreak();
            }
            catch (Exception e) { Log.Warning("[AIPawn] expansion: " + e.Message); }
        }

        Room HomeRoom()
        {
            var map = pawn.Map;
            var bed = pawn.ownership?.OwnedBed;
            Room room = null;
            if (bed != null && bed.Spawned && bed.Map == map) room = bed.GetRoom();
            else if (hutOrigin.IsValid && hutOrigin.InBounds(map)) room = (hutOrigin + new IntVec3(1, 0, 1)).GetRoom(map);
            if (room == null || room.PsychologicallyOutdoors || room.TouchesMapEdge || room.CellCount > 120) return null;
            return room;
        }

        static bool RoomHas(Room room, string defName) =>
            room.ContainedAndAdjacentThings.Any(t => t.def.defName == defName || (t.def.entityDefToBuild as ThingDef)?.defName == defName);

        // a heater when home is cold (needs power), a passive cooler when it is hot (just wood)
        void ClimateCare()
        {
            var room = HomeRoom();
            if (room == null) return;
            var map = pawn.Map;
            float temp = room.Temperature;
            float min = pawn.GetStatValue(StatDefOf.ComfyTemperatureMin), max = pawn.GetStatValue(StatDefOf.ComfyTemperatureMax);
            if (temp < min - 2f && Researched("Electricity") && generatorCell.IsValid && !RoomHas(room, "Heater"))
            {
                var heater = Def("Heater");
                var spot = room.Cells.Where(c => c.Standable(map) && c.GetEdifice(map) == null && !c.GetThingList(map).Any(t => t is Blueprint || t is Frame || t.def.category == ThingCategory.Item)
                                                 && !GenAdj.CardinalDirections.Any(off => (c + off).GetDoor(map) != null))
                                     .OrderBy(c => c.DistanceTo(generatorCell)).FirstOrDefault();
                if (heater != null && spot.IsValid && spot.DistanceTo(generatorCell) <= 6f && CanPlace(heater, spot, Rot4.North, null))
                {
                    Place(heater, spot, Rot4.North, null);
                    WriteLog("[climate] home is cold: planned a heater");
                    EnableWork("Construction");
                }
            }
            else if (temp > max + 2f && !RoomHas(room, "PassiveCooler"))
            {
                var pc = Def("PassiveCooler");
                if (pc != null && !pc.IsResearchFinished) return; // 1.6+: the passive cooler needs its own research first
                var stuff = pc != null ? StuffFor(pc) : null;
                var spot = room.Cells.Where(c => c.Standable(map) && c.GetEdifice(map) == null && !c.GetThingList(map).Any(t => t is Blueprint || t is Frame)
                                                 && !GenAdj.CardinalDirections.Any(off => (c + off).GetDoor(map) != null)).FirstOrDefault();
                if (pc != null && spot.IsValid && CanPlace(pc, spot, Rot4.North, stuff))
                {
                    Place(pc, spot, Rot4.North, stuff);
                    WriteLog("[climate] home is hot: planned a passive cooler");
                    EnableWork("Construction", "Hauling");
                }
            }
        }

        // ---------------------------------------------------------------------
        // hot home: hold the door open while outside is cooler, and let the campfire burn down.
        // Undone when the home cools off; the door shuts the moment danger shows up.
        // (A vanilla campfire heats up to 28C and has no off switch: only an empty campfire stops heating.)
        // ---------------------------------------------------------------------
        bool fuelPaused;
        List<IntVec3> ventedDoors = new List<IntVec3>();
        static readonly System.Reflection.FieldInfo HoldOpenField = typeof(Building_Door).GetField("holdOpenInt",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        static readonly System.Reflection.MethodInfo DoorOpenMethod = typeof(Building_Door).GetMethod("DoorOpen",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);

        void SetHoldOpen(Building_Door d, bool open)
        {
            if (HoldOpenField == null || d == null) return;
            HoldOpenField.SetValue(d, open);
            if (!open || d.Open || DoorOpenMethod == null) return;
            try
            {
                var ps = DoorOpenMethod.GetParameters();
                DoorOpenMethod.Invoke(d, ps.Length == 0 ? null : ps.Select(p => p.HasDefaultValue ? p.DefaultValue : (object)110).ToArray());
            }
            catch { } // held open anyway: it stays open the next time someone walks through
        }

        void VentHome()
        {
            var map = pawn?.Map;
            if (map == null || pawn.Dead) return;
            int R(float f) => Mathf.RoundToInt(f);
            var room = HomeRoom();
            bool danger = dangerActive || Enemies(map, 90f).Count > 0;
            float min = pawn.GetStatValue(StatDefOf.ComfyTemperatureMin), max = pawn.GetStatValue(StatDefOf.ComfyTemperatureMax);
            float outside = map.mapTemperature.OutdoorTemp, inside = room?.Temperature ?? outside;

            // door: open when home is too warm and outside is clearly cooler (but not freezing); close when cool, or on danger
            bool venting = ventedDoors.Count > 0;
            bool open = room != null && !danger &&
                        (venting ? inside > max - 3f && outside < inside - 0.5f && inside > min + 1f
                                 : inside > max + 0.5f && outside < inside - 2f && outside > min - 5f);
            if (open && !venting)
            {
                foreach (var c in room.BorderCells)
                {
                    var d = c.InBounds(map) ? c.GetDoor(map) : null;
                    if (d == null || ventedDoors.Contains(d.Position)) continue;
                    // only doors that lead outside: an inner door would just push the heat into the next room
                    if (!GenAdj.CardinalDirections.Any(off => { var n = d.Position + off; var r = n.InBounds(map) ? n.GetRoom(map) : null; return r != null && r != room && r.UsesOutdoorTemperature; })) continue;
                    if (HoldOpenField != null && (bool)HoldOpenField.GetValue(d)) continue; // already held open by the player
                    SetHoldOpen(d, true);
                    ventedDoors.Add(d.Position);
                }
                if (ventedDoors.Count > 0)
                    WriteLog("[climate] home is " + R(inside) + "C, outside " + R(outside) + "C: holding the door open to let the heat out");
            }
            else if (!open && venting)
            {
                foreach (var c in ventedDoors) if (c.InBounds(map)) SetHoldOpen(c.GetDoor(map), false);
                ventedDoors.Clear();
                WriteLog("[climate] " + (danger ? "danger: shutting the door" : "home is " + R(inside) + "C now: door closed again"));
            }

            // campfire: stop refuelling while home is too hot, so it burns down; refuel again once it cools.
            // A cooking fire keeps burning while there are fewer than 3 meals: food beats a few degrees.
            if (room == null) return;
            var fires = room.ContainedAndAdjacentThings
                .Where(t => t.def.building != null && t.GetRoom() == room && t.TryGetComp<CompRefuelable>() != null
                            && t.TryGetComp<CompHeatPusher>() != null && t.TryGetComp<CompPowerTrader>() == null)
                .ToList();
            if (fires.Count == 0) { fuelPaused = false; return; }
            int meals = map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree)
                .Where(t => t.def.IsIngestible && t.def.ingestible.IsMeal && !t.IsForbidden(pawn)).Sum(t => t.stackCount);
            bool tooHot = fuelPaused ? inside > max - 2f : inside > max + 1f;
            foreach (var f in fires)
            {
                var fuel = f.TryGetComp<CompRefuelable>();
                bool cookingFire = f is IBillGiver;
                bool pause = tooHot && !(cookingFire && meals < 3);
                if (pause && fuel.allowAutoRefuel)
                {
                    fuel.allowAutoRefuel = false;
                    fuelPaused = true;
                    WriteLog("[climate] home is " + R(inside) + "C: stopped refuelling the " + f.LabelShort + " so it burns down");
                }
                else if (!pause && fuelPaused && !fuel.allowAutoRefuel)
                {
                    fuel.allowAutoRefuel = true;
                    WriteLog("[climate] " + (tooHot ? "only " + meals + " meals left: refuelling the " + f.LabelShort + " for cooking"
                                                    : "home is " + R(inside) + "C now: refuelling the " + f.LabelShort + " again"));
                }
            }
            if (!tooHot) fuelPaused = false;
        }

        // ---------------------------------------------------------------------
        // heat: dress light, and say why she overheats so easily
        // ---------------------------------------------------------------------
        bool heatInfoLogged;
        int lastStripTick = -999999;

        float TempSeverity(HediffDef def)
        {
            try { return pawn.health?.hediffSet?.GetFirstHediffOfDef(def)?.Severity ?? 0f; } catch { return 0f; }
        }

        bool HotOutside()
        {
            try { return pawn.Map.mapTemperature.OutdoorTemp > pawn.GetStatValue(StatDefOf.ComfyTemperatureMax); } catch { return false; }
        }

        static float Stat(Thing t, StatDef s) { try { return t.GetStatValue(s); } catch { return 0f; } }

        // winter gear: lots of cold protection, or it actually makes heat worse. Armor stays on.
        bool TooWarmToWear(Apparel a)
        {
            if (a == null || !HotOutside()) return false;
            if (Stat(a, StatDefOf.ArmorRating_Sharp) > 0.4f) return false;
            return Stat(a, StatDefOf.Insulation_Heat) < 0f || Stat(a, StatDefOf.Insulation_Cold) >= 15f;
        }

        void HeatCare()
        {
            if (pawn.apparel == null) return;
            var worn = pawn.apparel.WornApparel.ToList();
            if (!heatInfoLogged)
            {
                heatInfoLogged = true;
                float min = pawn.GetStatValue(StatDefOf.ComfyTemperatureMin), max = pawn.GetStatValue(StatDefOf.ComfyTemperatureMax);
                WriteLog("[climate] comfortable " + (int)min + " to " + (int)max + " C, heatstroke above about " + (int)(max + 10) + " C. Wearing: " +
                         string.Join(", ", worn.Select(a => a.LabelShort + " (cold " + (int)Stat(a, StatDefOf.Insulation_Cold) + ", heat " + (int)Stat(a, StatDefOf.Insulation_Heat) + ")")));
            }
            if (!HotOutside() || dangerActive || pawn.Drafted || pawn.Downed) return;
            int now = Find.TickManager.TicksGame;
            if (now - lastStripTick < 2500) return;
            var off = worn.FirstOrDefault(TooWarmToWear);
            if (off == null) return;
            lastStripTick = now;
            if (Order(JobMaker.MakeJob(JobDefOf.RemoveApparel, off)))
            {
                WriteLog("[climate] too hot: taking off the " + off.LabelShort);
                Remember("took off my " + off.LabelShort + ", way too hot for it");
                EnableWork("Hauling"); // it gets carried into storage, ready for winter
            }
        }

        // ---------------------------------------------------------------------
        // sickness, hypothermia, heatstroke
        // ---------------------------------------------------------------------
        // real illness (flu, plague, infection...) or a serious wound; a tended scratch does not keep her in bed
        bool Sick()
        {
            try
            {
                if (HealthAIUtility.ShouldSeekMedicalRestUrgent(pawn)) return true;
                if (pawn.health.hediffSet.HasImmunizableNotImmuneHediff()) return true;
                return HealthPct() < 0.75f && HealthAIUtility.ShouldSeekMedicalRest(pawn);
            }
            catch { return false; }
        }

        string SickOverride(string action)
        {
            try
            {
                if (action == "fight" || action == "flee" || Enemies(pawn.Map, 70f).Count > 0) return null;
                var hs = pawn.health?.hediffSet;
                if (hs == null) return null;
                // the first stage is harmless and comes and goes with every warm afternoon: only act once it is "minor" or worse
                if (TempSeverity(HediffDefOf.Hypothermia) >= 0.2f || TempSeverity(HediffDefOf.Heatstroke) >= 0.2f)
                {
                    if (action == "find_shelter" || action == "rest" || action == "wear_clothes" || action == "tend_self") return null;
                    WriteLog("[health] freezing or overheating -> going home");
                    return pawn.ownership?.OwnedBed != null ? "rest" : "find_shelter";
                }
                // bleeding: bandage first, a nap won't stop the blood. But a light bleed waits while she is starving: eat, then bandage.
                float bloodLoss = TempSeverity(HediffDefOf.BloodLoss);
                bool starving = (pawn.needs?.food?.CurLevelPercentage ?? 1f) < 0.12f;
                bool badBleed = hs.BleedRateTotal > 0.3f || bloodLoss > 0.3f;
                if (action == "eat" && starving && !badBleed) return null;
                if (action != "tend_self" && hs.BleedRateTotal > 0.05f && pawn.health.HasHediffsNeedingTend(false))
                {
                    WriteLog("[health] bleeding -> bandaging the wounds first");
                    return "tend_self";
                }
                if (Sick())
                {
                    if (action == "tend_self" || action == "rest" || action == "eat") return null;
                    bool tend = pawn.health.HasHediffsNeedingTend(false);
                    WriteLog("[health] sick or injured -> " + (tend ? "treating it" : "resting in bed"));
                    return tend ? "tend_self" : "rest";
                }
            }
            catch { }
            return null;
        }

        // ---------------------------------------------------------------------
        // making clothes
        // ---------------------------------------------------------------------
        bool ColdOutside() { try { return pawn.Map.mapTemperature.OutdoorTemp < 5f; } catch { return false; } }

        bool HasParka() => pawn.apparel?.WornApparel.Any(a => a.def.defName == "Apparel_Parka") ?? false;

        RecipeDef ClothesRecipe()
        {
            var names = new List<string>();
            if (ColdOutside() && !HasParka()) names.Add("Make_Apparel_Parka");
            // hot climate: a duster and a cowboy hat keep the sun off
            if (HotOutside())
            {
                var worn = pawn.apparel?.WornApparel;
                if (worn != null && !worn.Any(a => a.def.defName == "Apparel_Duster")) names.Add("Make_Apparel_Duster");
                if (worn != null && !worn.Any(a => a.def.defName == "Apparel_CowboyHat")) names.Add("Make_Apparel_CowboyHat");
            }
            if ((pawn.apparel?.WornApparelCount ?? 0) < 3) { names.Add("Make_Apparel_BasicShirt"); names.Add("Make_Apparel_Pants"); names.Add("Make_Apparel_TribalA"); }
            foreach (var n in names)
            {
                var r = DefDatabase<RecipeDef>.GetNamedSilentFail(n);
                if (r == null || !r.AvailableNow) continue;
                // only something she isn't wearing yet and can put on over what she has (a second shirt is no use; pants are).
                // The parka in the cold may replace a duster, that's the point of it.
                var product = r.ProducedThingDef;
                if (product != null && n != "Make_Apparel_Parka" && pawn.apparel != null)
                {
                    if (pawn.apparel.WornApparel.Any(a => a.def == product)) continue;
                    try { if (!pawn.apparel.CanWearWithoutDroppingAnything(product)) continue; } catch { }
                }
                return r;
            }
            return null;
        }

        bool ClothesNeeded() => ClothesRecipe() != null;

        bool TryCraftClothes()
        {
            var recipe = ClothesRecipe();
            if (recipe == null) return false;
            var map = pawn.Map;
            if (!MyBuildings().Any(b => b is IBillGiver && b.def.AllRecipes != null && b.def.AllRecipes.Contains(recipe)))
            {
                // no workbench for it yet: a tailoring bench if she knows how, otherwise a crafting spot
                var users = recipe.AllRecipeUsers.ToList();
                var bench = users.FirstOrDefault(u => u.defName == "HandTailoringBench" && Researched("ComplexClothing"))
                            ?? users.FirstOrDefault(u => u.defName == "CraftingSpot");
                if (bench == null) return false;
                if (MyBuildingsOrPlanned(bench)) { EnableWork("Construction", "Hauling"); return ReleaseToVanilla(); }
                var stuff = StuffFor(bench);
                if (PlaceInside(bench, stuff, out _))
                {
                    Remember("set up a " + bench.label + " inside the house to make clothes");
                    WriteLog("[craft] planned a " + bench.label + " inside the house");
                    EnableWork("Construction", "Hauling");
                    return ReleaseToVanilla();
                }
                var anchor = HomeCenter();
                for (int i = 0; i < 120; i++)
                {
                    var c = anchor + new IntVec3(Rand.RangeInclusive(-6, 6), 0, Rand.RangeInclusive(-6, 6));
                    bool ok = true;
                    foreach (var cell in GenAdj.OccupiedRect(c, Rot4.North, bench.size))
                        if (!GoodCell(cell) || cell.GetEdifice(map) != null || InHutArea(cell) || InRect(cell, storeroomOrigin, 0) || InRect(cell, freezerOrigin, 0)) { ok = false; break; }
                    if (!ok || !CanPlace(bench, c, Rot4.North, stuff)) continue;
                    Place(bench, c, Rot4.North, stuff);
                    Remember("set up a " + bench.label + " to make clothes");
                    WriteLog("[craft] planned a " + bench.label);
                    EnableWork("Construction", "Hauling");
                    return ReleaseToVanilla();
                }
                return false;
            }
            foreach (var b in MyBuildings())
            {
                if (!(b is IBillGiver g) || b.def.AllRecipes == null || !b.def.AllRecipes.Contains(recipe)) continue;
                if (g.BillStack.Bills.Any(x => x.recipe == recipe)) continue;
                var bill = recipe.MakeNewBill();
                if (bill is Bill_Production bp)
                {
                    bp.repeatMode = BillRepeatModeDefOf.TargetCount;
                    bp.targetCount = 1;
                    bp.includeEquipped = true; // what she wears counts too
                }
                g.BillStack.AddBill(bill);
                WriteLog("[craft] new job at " + b.LabelShort + ": " + recipe.label);
                break;
            }
            Remember("making myself " + recipe.ProducedThingDef?.label);
            EnableWork("Tailoring", "Crafting", "Hauling");
            return ReleaseToVanilla();
        }

        bool MyBuildingsOrPlanned(ThingDef def)
        {
            var map = pawn.Map;
            if (MyBuildings().Any(b => b.def == def)) return true;
            return map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
                .Any(t => t.def.entityDefToBuild == def && (t.Faction == pawn.Faction || t.Faction == Faction.OfPlayer));
        }

        // ---------------------------------------------------------------------
        // trading: steel and components for power/turret builds
        // ---------------------------------------------------------------------
        void BuyMaterials(TradeDeal deal, int keepSilver, List<string> bought)
        {
            if (!Researched("Electricity")) return;
            Buy(deal, d => d == ThingDefOf.ComponentIndustrial, 8 - CountOnMap(ThingDefOf.ComponentIndustrial), keepSilver, bought);
            Buy(deal, d => d == ThingDefOf.Steel, 250 - CountOnMap(ThingDefOf.Steel), keepSilver, bought);
        }

        // everything of hers on the map, including what she just bought and is still lying by the trader
        int CountOnMap(ThingDef def)
        {
            var map = pawn.Map;
            int n = map.listerThings.ThingsOfDef(def).Where(t => t.Spawned && !t.Position.Fogged(map) && !t.IsForbidden(pawn)).Sum(t => t.stackCount);
            if (pawn.inventory?.innerContainer != null) n += pawn.inventory.innerContainer.Where(t => t.def == def).Sum(t => t.stackCount);
            return n;
        }

        // ---------------------------------------------------------------------
        // shelves, crates and other storage furniture: use them for her things
        // ---------------------------------------------------------------------
        readonly HashSet<int> storageSeen = new HashSet<int>();

        void UseStorageFurniture()
        {
            var map = pawn.Map;
            var home = HomeCenter();
            foreach (var b in map.listerBuildings.allBuildingsColonist.OfType<Building_Storage>().ToList())
            {
                if (!b.Spawned || b.Position.DistanceTo(home) > 30f || storageSeen.Contains(b.thingIDNumber)) continue;
                storageSeen.Add(b.thingIDNumber);
                var s = b.GetStoreSettings();
                if (s == null) continue;
                // a fresh crate allows nothing at all: open it to everything it can hold
                bool opened = false;
                if (s.filter.AllowedDefCount == 0)
                {
                    s.filter.SetAllowAll(b.def.building?.fixedStorageSettings?.filter);
                    // food rots in a crate and belongs in the pantry or freezer; rock chunks would just fill it up
                    s.filter.SetAllow(ThingCategoryDefOf.Foods, false);
                    s.filter.SetAllow(ThingCategoryDefOf.Chunks, false);
                    opened = true;
                }
                s.filter.SetAllow(ThingCategoryDefOf.Corpses, false);
                var rotten = DefDatabase<SpecialThingFilterDef>.GetNamedSilentFail("AllowRotten");
                if (rotten != null) s.filter.SetAllow(rotten, false);
                // above the outdoor stockpiles, so things move into the furniture; the indoor pantry still wins for food
                if (s.Priority < StoragePriority.Preferred) s.Priority = StoragePriority.Preferred;
                WriteLog("[storage] using the " + b.LabelShort + " for her things" + (opened ? " (it allowed nothing: now takes " + s.filter.AllowedDefCount + " kinds of items)" : ""));
                EnableWork("Hauling");
            }
        }

        // ---------------------------------------------------------------------
        // what she should know about all this
        // ---------------------------------------------------------------------
        void ExpansionSituation(List<string> list)
        {
            try
            {
                var hs = pawn.health?.hediffSet;
                if (TempSeverity(HediffDefOf.Hypothermia) >= 0.2f) list.Add("You are freezing (hypothermia): get home and warm up, wear warm clothes.");
                else if (TempSeverity(HediffDefOf.Hypothermia) > 0f) list.Add("You feel a bit chilly; fine for now.");
                if (TempSeverity(HediffDefOf.Heatstroke) >= 0.2f) list.Add("You are overheating (heatstroke): get indoors out of the heat.");
                else if (TempSeverity(HediffDefOf.Heatstroke) > 0f) list.Add("You feel a bit hot; fine for now, just don't overdo it.");
                if (Sick()) list.Add("You are sick or badly injured: rest in bed until you are better (rest, tend_self).");
                PartnerSituation(list);
                SmokeSituation(list);
                ToolsSituation(list);
                if (FiresAtHome().Count > 0) list.Add("FIRE at your home! It spreads fast: beat it out right now.");
                var flamer = Enemies(pawn.Map, 90f).FirstOrDefault(Incendiary);
                if (flamer != null) list.Add(flamer.LabelShort + " carries a fire weapon: stay well out of its reach and shoot from far away.");
                int run = Runaways(pawn.Map, 70f).Count;
                if (run > 0 && Enemies(pawn.Map, 90f).Count == 0)
                    list.Add((run == 1 ? "An enemy is" : "Some enemies are") + " running away and leaving. Your call: shoot them as they go (fight) or let them leave.");
                var room = HomeRoom();
                if (room != null)
                {
                    float t = room.Temperature;
                    float min = pawn.GetStatValue(StatDefOf.ComfyTemperatureMin), max = pawn.GetStatValue(StatDefOf.ComfyTemperatureMax);
                    list.Add(t < min ? "Your home is cold." : t > max ? "Your home is too hot." : "Your home is a comfortable temperature.");
                }
                if (ClothesNeeded()) list.Add(ColdOutside() && !HasParka() ? "It is cold and you have no parka: make one (craft)."
                                            : HotOutside() ? "It is hot: a duster or cowboy hat would keep the sun off (craft)." : "You need more clothes: make some (craft).");
                if (HotOutside()) list.Add("It is hot outside: do outdoor work in the cool morning or evening, stay in the shade or indoors at midday.");
                if (generatorCell.IsValid) list.Add("You have a wood generator: it needs wood to keep running.");
                if (freezerZoneMade) list.Add("Your freezer keeps meat from rotting.");
            }
            catch { }
        }
    }
}
