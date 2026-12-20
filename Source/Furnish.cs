using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AIPawn
{
    // Basic furniture and tidy zones.
    // - furniture: a table with a seat next to it (no "ate without table"), a shelf, and by the bed an end table and a dresser
    // - zones: the pantry lives in a kitchen/workshop rather than the bedroom, and stockpile cells under furniture are dropped
    public partial class PawnBrain
    {
        // ---------------------------------------------------------------------
        // what is in or planned for her rooms
        // ---------------------------------------------------------------------
        List<Room> HomeRooms()
        {
            var map = pawn.Map; var home = HomeCenter();
            var rooms = new List<Room>();
            foreach (var c in GenRadial.RadialCellsAround(home, 30f, true))
            {
                if (!c.InBounds(map)) continue;
                var r = c.GetRoom(map);
                if (r != null && !rooms.Contains(r) && OurRoom(r)) rooms.Add(r);
            }
            return rooms;
        }

        // a built thing, or a blueprint/frame of one, of a kind she wants, inside one of her rooms
        struct Piece { public ThingDef def; public IntVec3 pos; public Rot4 rot; public Room room; }

        List<Piece> PiecesInRooms(List<Room> rooms, Func<ThingDef, bool> want)
        {
            var map = pawn.Map;
            var res = new List<Piece>();
            foreach (var room in rooms)
                foreach (var t in room.ContainedAndAdjacentThings)
                {
                    ThingDef def = t.def;
                    if (t is Blueprint || t is Frame) def = t.def.entityDefToBuild as ThingDef;
                    else if (!(t is Building)) continue;
                    if (def == null || !want(def) || t.Position.GetRoom(map) != room) continue;
                    if (res.Any(p => p.pos == t.Position && p.def == def)) continue;
                    res.Add(new Piece { def = def, pos = t.Position, rot = t.Rotation, room = room });
                }
            return res;
        }

        static bool IsTable(ThingDef d) => d.surfaceType == SurfaceType.Eat && d.building != null && !d.building.isSittable;
        static bool IsSeat(ThingDef d) => d.building != null && d.building.isSittable;
        static bool IsShelf(ThingDef d) => d.thingClass != null && typeof(Building_Storage).IsAssignableFrom(d.thingClass) && !d.defName.Contains("Hopper");

        // a free floor cell inside the room: nothing built or planned, not next to a door, not a workbench's standing spot
        bool FreeFloor(IntVec3 c, Room room)
        {
            var map = pawn.Map;
            if (!c.InBounds(map) || c.GetRoom(map) != room || !c.Standable(map) || c.GetFirstBuilding(map) != null) return false;
            if (c.GetThingList(map).Any(t => t is Blueprint || t is Frame)) return false;
            if (GenAdj.CellsAdjacent8Way(new TargetInfo(c, map)).Any(n => n.InBounds(map) && n.GetDoor(map) != null)) return false;
            return !InteractionSpots(room).Contains(c);
        }

        // where people stand to use workbenches, campfires and the like (built or planned), cached for this tick
        Room spotsRoom; int spotsTick = -1; HashSet<IntVec3> spots = new HashSet<IntVec3>();
        HashSet<IntVec3> InteractionSpots(Room room)
        {
            int now = Find.TickManager.TicksGame;
            if (room == spotsRoom && now == spotsTick) return spots;
            spotsRoom = room; spotsTick = now; spots = new HashSet<IntVec3>();
            var map = pawn.Map;
            foreach (var t in room.ContainedAndAdjacentThings)
            {
                if (!(t is Building || t is Blueprint || t is Frame)) continue;
                var d = t is Blueprint || t is Frame ? t.def.entityDefToBuild as ThingDef : t.def;
                if (d != null && d.hasInteractionCell) spots.Add(ThingUtility.InteractionCellWhenAt(d, t.Position, t.Rotation, map));
            }
            return spots;
        }

        bool Afford(ThingDef def, ThingDef stuff)
        {
            int need = (stuff != null ? def.CostStuffCount : 0) + 5;
            int wood = pawn.Map.listerThings.ThingsOfDef(ThingDefOf.WoodLog).Sum(t => t.stackCount);
            if (stuff == ThingDefOf.WoodLog && wood < need) TryChopWood(6);
            return true; // the blueprint waits for the wood either way
        }

        bool Planned(string what, ThingDef def, ThingDef stuff)
        {
            Afford(def, stuff);
            Remember("planned " + what);
            WriteLog("[build] planned " + what);
            EnableWork("Construction", "Hauling");
            return ReleaseToVanilla();
        }

        // ---------------------------------------------------------------------
        // one piece of basic furniture per call, most useful first
        // ---------------------------------------------------------------------
        int lastFurnishTick = -999999;

        bool TryFurnish()
        {
            int now = Find.TickManager.TicksGame;
            if (now - lastFurnishTick < 600) return false;
            lastFurnishTick = now;
            var rooms = HomeRooms();
            if (rooms.Count == 0) return false;
            bool complex = Researched("ComplexFurniture");

            // 1. a table, and a seat right beside it: eating without one sours her mood every meal
            var tables = PiecesInRooms(rooms, IsTable);
            if (tables.Count == 0)
            {
                var table = Def("Table1x2c") ?? Def("Table2x2c");
                if (table != null && PlaceInside(table, StuffFor(table), out _))
                    return Planned("a table so I don't eat off the floor", table, StuffFor(table));
            }
            else
            {
                var seats = PiecesInRooms(rooms, IsSeat);
                var t0 = tables[0];
                var tableCells = GenAdj.OccupiedRect(t0.pos, t0.rot, t0.def.size).Cells.ToList();
                bool seated = seats.Any(s => tableCells.Any(tc => tc.AdjacentToCardinal(s.pos)));
                if (!seated)
                {
                    var seat = complex ? Def("DiningChair") ?? Def("Stool") : Def("Stool");
                    if (seat != null && PlaceSeat(seat, t0, tableCells))
                        return Planned("a " + seat.label + " at the table", seat, StuffFor(seat));
                }
            }

            // 2. by the bed: an end table at its head and a dresser close by (they make the bed more restful)
            var bed = pawn.ownership?.OwnedBed;
            if (complex && bed != null && bed.Spawned && bed.Map == pawn.Map)
            {
                var bedRoom = bed.GetRoom();
                if (bedRoom != null && !bedRoom.PsychologicallyOutdoors)
                {
                    var near = PiecesInRooms(new List<Room> { bedRoom }, d => d.defName == "EndTable" || d.defName == "Dresser");
                    foreach (var name in new[] { "EndTable", "Dresser" })
                    {
                        if (near.Any(p => p.def.defName == name)) continue;
                        var def = Def(name);
                        if (def != null && PlaceByBed(def, bed, bedRoom))
                            return Planned("a " + def.label + " by my bed", def, StuffFor(def));
                    }
                }
            }

            // 3. a shelf, so her things stand indoors instead of piling on the floor
            if (PiecesInRooms(rooms, IsShelf).Count == 0)
            {
                foreach (var name in new[] { "Shelf", "ShelfSmall" })
                {
                    var shelf = Def(name);
                    if (shelf != null && shelf.IsResearchFinished && PlaceInside(shelf, StuffFor(shelf), out _))
                        return Planned("a " + shelf.label + " for my things", shelf, StuffFor(shelf));
                }
            }
            return false;
        }

        // a seat on a free floor cell touching the table, turned to face it
        bool PlaceSeat(ThingDef seat, Piece table, List<IntVec3> tableCells)
        {
            var stuff = StuffFor(seat);
            foreach (var tc in tableCells)
                foreach (var off in GenAdj.CardinalDirections)
                {
                    var c = tc + off;
                    if (tableCells.Contains(c) || !FreeFloor(c, table.room)) continue;
                    var rot = Rot4.FromIntVec3(tc - c);
                    if (!CanPlace(seat, c, rot, stuff)) continue;
                    Place(seat, c, rot, stuff);
                    return true;
                }
            return false;
        }

        // end table: beside the head of the bed; dresser: anywhere within two cells of the bed. Both must link to the bed.
        bool PlaceByBed(ThingDef def, Building_Bed bed, Room room)
        {
            var map = pawn.Map; var stuff = StuffFor(def);
            var bedRect = bed.OccupiedRect();
            foreach (var c in GenRadial.RadialCellsAround(bed.Position, 3f, false).OrderBy(x => x.DistanceTo(bed.Position)))
            {
                if (bedRect.Contains(c)) continue;
                foreach (var rot in new[] { bed.Rotation, Rot4.North, Rot4.East, Rot4.South, Rot4.West })
                {
                    var rect = GenAdj.OccupiedRect(c, rot, def.size);
                    if (rect.Cells.Any(x => bedRect.Contains(x) || !FreeFloor(x, room))) continue;
                    bool links;
                    try { links = CompAffectedByFacilities.CanPotentiallyLinkTo_Static(def, c, rot, bed.def, bed.Position, bed.Rotation, map); }
                    catch { links = rect.Cells.Any(x => bedRect.Cells.Any(b => x.AdjacentToCardinal(b))); }
                    if (!links || !CanPlace(def, c, rot, stuff)) continue;
                    Place(def, c, rot, stuff);
                    return true;
                }
            }
            return false;
        }

        // ---------------------------------------------------------------------
        // zones
        // ---------------------------------------------------------------------
        // a stockpile cell under a bed, campfire or table can never hold anything: drop it from the zone
        void ZoneCare()
        {
            var map = pawn.Map;
            if (map == null) return;
            var home = HomeCenter();
            foreach (var zone in map.zoneManager.AllZones.OfType<Zone_Stockpile>().ToList())
            {
                if (zone.Cells.Count == 0 || zone.Position.DistanceTo(home) > 40f) continue;
                var bad = zone.Cells.Where(c =>
                {
                    var b = c.GetFirstBuilding(map);
                    if (b != null && !(b is Building_Storage) && !(b is Building_Door)) return true;
                    return c.GetThingList(map).Any(t => (t is Blueprint || t is Frame) && t.def.entityDefToBuild is ThingDef d
                                                          && !typeof(Building_Storage).IsAssignableFrom(d.thingClass) && d.building != null);
                }).ToList();
                if (bad.Count == 0) continue;
                foreach (var c in bad) zone.RemoveCell(c);
                WriteLog("[zone] " + zone.label + ": dropped " + bad.Count + " cell(s) under furniture");
                if (zone.Cells.Count == 0) zone.Delete();
            }
            MovePantryOutOfBedroom();
        }

        // the room for the pantry: a kitchen or workshop beats the bedroom (a campfire warms bedrooms and food rots faster in the warmth)
        Room PantryRoom(int need, out List<IntVec3> cells)
        {
            cells = null;
            var map = pawn.Map;
            Room best = null; float bestScore = float.MinValue;
            foreach (var room in HomeRooms())
            {
                if (room.TouchesMapEdge || room.CellCount > 120) continue;
                var free = room.Cells.Where(c => c.Roofed(map) && c.GetZone(map) == null && FreeFloor(c, room)
                                                 && !InRect(c, freezerOrigin, 0) && !InRect(c, storeroomOrigin, 0)).ToList();
                if (free.Count < need) continue;
                float score = (room.Role == RoomRoleDefOf.Bedroom ? 0f : 20f) - room.Cells.First().DistanceTo(HomeCenter()) * 0.3f;
                if (score > bestScore) { bestScore = score; best = room; cells = free; }
            }
            return best;
        }

        void MovePantryOutOfBedroom()
        {
            var map = pawn.Map;
            var pantry = map.zoneManager.AllZones.OfType<Zone_Stockpile>()
                .FirstOrDefault(z => z.settings.Priority == StoragePriority.Important && z.Cells.Count > 0
                                     && z.settings.filter.Allows(ThingDefOf.MealSimple) && z.settings.filter.Allows(ThingDefOf.MedicineHerbal)
                                     && z.Position.DistanceTo(HomeCenter()) < 40f);
            if (pantry == null) return;
            var room = pantry.Cells[0].GetRoom(map);
            if (room == null || room.Role != RoomRoleDefOf.Bedroom) return;
            var better = PantryRoom(4, out var cells);
            if (better == null || better == room) return;
            var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
            map.zoneManager.RegisterZone(zone);
            foreach (var c in cells.Take(6)) zone.AddCell(c);
            zone.settings.CopyFrom(pantry.settings);
            pantry.Delete();
            KeepFoodOutOfOutdoorStorage(zone);
            WriteLog("[zone] moved the pantry out of the bedroom (" + zone.Cells.Count + " cells in the " + (better.Role?.label ?? "other room") + ")");
            Remember("moved the food out of my bedroom into the " + (better.Role?.label ?? "other room"));
            EnableWork("Hauling");
        }
    }
}
