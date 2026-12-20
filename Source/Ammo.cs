using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace AIPawn
{
    // Combat Extended: guns eat ammo. When she runs low on rounds for her own gun and knows how to make them
    // (Gunsmithing for the loading bench, and the recipe's own research), she sets up the bench and keeps a stock.
    // Without CE (or with a gun that needs no ammo) none of this does anything.
    public partial class PawnBrain
    {
        int ammoTick = -999999;
        string ammoLastNote = "";

        void AmmoNote(string s)
        {
            if (s == ammoLastNote) return; // say each thing once, not every check
            ammoLastNote = s;
            WriteLog("[ammo] " + s);
        }

        // a recipe she can use now that makes one of the ammo kinds her gun takes; plain steel-only recipes first
        RecipeDef AmmoRecipe(List<ThingDef> ammoKinds, out ThingDef ammo)
        {
            ammo = null;
            foreach (var a in ammoKinds)
            {
                var r = DefDatabase<RecipeDef>.AllDefs
                    .Where(x => x.products != null && x.products.Any(p => p.thingDef == a) && x.AvailableNow && x.AllRecipeUsers.Any())
                    .OrderBy(x => x.ingredients?.Count ?? 0)
                    .FirstOrDefault();
                if (r != null) { ammo = a; return r; }
            }
            return null;
        }

        void AmmoCare()
        {
            int now = Find.TickManager.TicksGame;
            if (now - ammoTick < 2500) return;
            ammoTick = now;
            if (dangerActive || pawn.Map == null) return;
            var gun = pawn.equipment?.Primary;
            if (gun == null || !GunAmmo(gun, out var kinds, out int loaded) || kinds.Count == 0) return; // no CE, or no ammo needed
            int have = loaded + kinds.Sum(k => CountOnMap(k));

            var recipe = AmmoRecipe(kinds, out var ammo);
            if (recipe == null)
            {
                if (have < 100) AmmoNote("low on rounds for the " + gun.LabelShort + " (" + have + "), but she can't make them yet (needs research such as Gunsmithing)");
                return;
            }
            int batch = recipe.products.First(p => p.thingDef == ammo).count;
            int target = Math.Max(250, batch); // keep about this many of that kind on hand

            // a bench that makes it
            var benches = MyBuildings().Where(b => b is IBillGiver && recipe.AllRecipeUsers.Contains(b.def)).ToList();
            if (benches.Count == 0)
            {
                if (have >= target) return; // plenty for now: no need for a bench yet
                var benchDef = recipe.AllRecipeUsers.FirstOrDefault(u => u.BuildableByPlayer && u.IsResearchFinished);
                if (benchDef == null) { AmmoNote("no bench she can build makes " + ammo.label); return; }
                if (MyBuildingsOrPlanned(benchDef)) { EnableWork("Construction", "Hauling"); return; }
                if (!CanWork("Construction")) return;
                var stuff = StuffFor(benchDef);
                if (PlaceInside(benchDef, stuff, out _) || PlaceNearHome(benchDef, stuff))
                {
                    AmmoNote("planned a " + benchDef.label + " to make " + ammo.label + " (" + have + " rounds left)");
                    Remember("planned a " + benchDef.label + " to make my own ammo");
                    EnableWork("Construction", "Hauling");
                }
                return;
            }

            // keep a standing order: make more whenever the stock of that kind drops below the target
            foreach (var b in benches)
            {
                var giver = (IBillGiver)b;
                if (giver.BillStack.Bills.Any(x => x.recipe == recipe)) continue;
                try
                {
                    var bill = recipe.MakeNewBill();
                    if (bill is Bill_Production bp) { bp.repeatMode = BillRepeatModeDefOf.TargetCount; bp.targetCount = target; }
                    giver.BillStack.AddBill(bill);
                    AmmoNote("new job at the " + b.LabelShort + ": " + recipe.label + " (keeps " + target + " " + ammo.label + " on hand)");
                    Remember("set the " + b.LabelShort + " to keep my ammo stocked");
                }
                catch (Exception e) { Log.Warning("[AIPawn] ammo bill failed: " + e.Message); }
                break; // one bench is enough
            }
            if (have < target) EnableWork("Crafting", "Smithing", "Hauling");
        }

        // outdoors near home when no room inside has space: not in a walkway, not by a door, not on a zone
        bool PlaceNearHome(ThingDef def, ThingDef stuff)
        {
            var map = pawn.Map; var home = HomeCenter();
            for (int i = 0; i < 150; i++)
            {
                var c = home + new IntVec3(Rand.RangeInclusive(-8, 8), 0, Rand.RangeInclusive(-8, 8));
                if (!c.InBounds(map)) continue;
                bool ok = true;
                foreach (var x in GenAdj.OccupiedRect(c, Rot4.North, def.size))
                    if (!x.InBounds(map) || x.Fogged(map) || !x.Standable(map) || x.GetZone(map) != null || InHutArea(x)
                        || InRect(x, storeroomOrigin, 0) || InRect(x, freezerOrigin, 0)) { ok = false; break; }
                if (!ok || !CanPlace(def, c, Rot4.North, stuff) || BlocksWay(def, c, Rot4.North)) continue;
                Place(def, c, Rot4.North, stuff);
                return true;
            }
            return false;
        }
    }
}
