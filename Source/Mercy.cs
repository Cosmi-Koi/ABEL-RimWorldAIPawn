using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AIPawn
{
    // Downed enemies: she decides (finish_off or spare), the code makes sure it is really an enemy and the fight is over.
    // Corpses of strangers: hauled to a dump away from home, or burned when she has a crematorium.
    public partial class PawnBrain
    {
        // a downed enemy she may decide about: hostile, not a prisoner, not one of hers, still alive
        bool DownedEnemy(Pawn p) =>
            p != null && p != pawn && p.Spawned && !p.Dead && p.Downed && p.HostileTo(pawn)
            && p.Faction != pawn.Faction && !p.IsPrisoner && p.HostFaction == null && p.Map == pawn.Map;

        List<Pawn> DownedEnemiesNear(float range) =>
            pawn.Map.mapPawns.AllPawnsSpawned
                .Where(p => DownedEnemy(p) && (p.RaceProps.Humanlike || p.RaceProps.Animal) && p.Position.DistanceTo(pawn.Position) <= range && !p.Fogged())
                .OrderBy(p => p.Position.DistanceTo(pawn.Position)).ToList();

        // pronouns that follow the pawn's gender (women, men, and anyone the game gives no gender)
        static string Subj(Pawn p) => p?.gender == Gender.Female ? "she" : p?.gender == Gender.Male ? "he" : "they";
        static string Obj(Pawn p) => p?.gender == Gender.Female ? "her" : p?.gender == Gender.Male ? "him" : "them";
        static string Poss(Pawn p) => p?.gender == Gender.Female ? "her" : p?.gender == Gender.Male ? "his" : "their";

        void DownedEnemyLines(List<string> list)
        {
            var downed = DownedEnemiesNear(45f).Where(p => p.RaceProps.Humanlike).Take(3).ToList();
            if (downed.Count == 0) return;
            bool fightOver = Enemies(pawn.Map, 25f).Count == 0;
            foreach (var p in downed)
                list.Add(p.LabelShort + " (" + (p.Faction?.Name ?? "no faction") + ", enemy) lies DOWNED " + (int)p.Position.DistanceTo(pawn.Position) + " cells away." +
                         (fightOver ? " Your call: finish_off " + p.LabelShort + ", or spare " + Obj(p) + " (patch " + Obj(p) + " up where " + Subj(p) + " lies), or just leave " + Obj(p) + "."
                                    : " Deal with the ones still fighting first."));
        }

        Pawn PickDowned(Pawn target)
        {
            if (DownedEnemy(target)) return target;
            return DownedEnemiesNear(45f).FirstOrDefault(p => p.RaceProps.Humanlike) ?? DownedEnemiesNear(30f).FirstOrDefault();
        }

        bool TryFinishOff(Pawn target)
        {
            var victim = PickDowned(target);
            if (victim == null) return false;
            if (Enemies(pawn.Map, 20f).Count > 0) return false; // the fight isn't over: shooting the standing ones comes first
            if (!pawn.CanReach(victim, PathEndMode.Touch, Danger.Some)) return false;
            var job = JobMaker.MakeJob(JobDefOf.AttackMelee, victim);
            job.killIncappedTarget = true;
            if (!Order(job)) return false;
            WriteLog("[combat] finishing off the downed " + victim.LabelShort + (victim.Faction != null ? " (" + victim.Faction.Name + ")" : ""));
            Remember("finished off " + victim.LabelShort + ", an enemy lying wounded");
            return true;
        }

        bool TrySpare(Pawn target)
        {
            var p = PickDowned(target);
            if (p == null || !p.RaceProps.Humanlike) return false;
            if (Enemies(pawn.Map, 20f).Count > 0) return false;
            if (pawn.WorkTypeIsDisabled(WorkTypeDefOf.Doctor) || !pawn.CanReserveAndReach(p, PathEndMode.Touch, Danger.Some)) return false;
            bool needs = false;
            try { needs = p.health.HasHediffsNeedingTend(false); } catch { }
            if (!needs)
            {
                WriteLog("[mercy] " + p.LabelShort + " has nothing left to bandage: leaving " + Obj(p) + " be");
                Remember("let " + p.LabelShort + " live");
                return ReleaseToVanilla();
            }
            // herbal medicine at most: good medicine stays for her and her own people
            Thing med = null;
            var herbal = DefDatabase<ThingDef>.GetNamedSilentFail("MedicineHerbal");
            if (herbal != null)
                med = GenClosest.ClosestThingReachable(pawn.Position, pawn.Map, ThingRequest.ForDef(herbal), PathEndMode.ClosestTouch,
                                                       TraverseParms.For(pawn), 40f, t => !t.IsForbidden(pawn) && pawn.CanReserve(t));
            var j = med != null ? JobMaker.MakeJob(JobDefOf.TendPatient, p, med) : JobMaker.MakeJob(JobDefOf.TendPatient, p);
            if (med != null) j.count = 1;
            if (!Order(j)) return false;
            WriteLog("[mercy] sparing " + p.LabelShort + ": patching up " + Poss(p) + " wounds" + (med != null ? " with herbal medicine" : " with bare hands"));
            Remember("spared " + p.LabelShort + " and patched " + Obj(p) + " up");
            return true;
        }

        // ---------------------------------------------------------------------
        // corpses of strangers: burn them if she has a crematorium, otherwise a dump away from home
        // ---------------------------------------------------------------------
        const string CorpseDumpLabel = "Corpse dump";

        void CorpseCare()
        {
            var map = pawn.Map;
            if (map == null || dangerActive) return;
            var home = HomeCenter();
            bool strangers = map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>()
                .Any(c => c.Spawned && c.InnerPawn != null && c.InnerPawn.RaceProps.Humanlike && c.InnerPawn.Faction != pawn.Faction
                          && c.Position.DistanceTo(home) < 45f && !c.Position.Fogged(map));
            if (!strangers) return;
            var colonist = DefDatabase<SpecialThingFilterDef>.GetNamedSilentFail("AllowCorpsesColonist");

            // a crematorium: a bill that burns strangers' bodies (never her own people, never animals: those get butchered)
            var cremate = DefDatabase<RecipeDef>.GetNamedSilentFail("CremateCorpse");
            if (cremate != null)
                foreach (var b in MyBuildings())
                {
                    if (!(b is IBillGiver giver) || b.def.AllRecipes == null || !b.def.AllRecipes.Contains(cremate)) continue;
                    if (giver.BillStack.Bills.Any(x => x.recipe == cremate)) continue; // the player's own bill stays as it is
                    var bill = cremate.MakeNewBill();
                    if (bill is Bill_Production bp) bp.repeatMode = BillRepeatModeDefOf.Forever;
                    bill.ingredientFilter.SetDisallowAll();
                    bill.ingredientFilter.SetAllow(ThingCategoryDefOf.CorpsesHumanlike, true);
                    if (colonist != null) bill.ingredientFilter.SetAllow(colonist, false);
                    giver.BillStack.AddBill(bill);
                    WriteLog("[corpse] " + b.LabelShort + ": burning strangers' bodies");
                    EnableWork("Hauling", "Crafting");
                }

            // and a dump spot away from home, so nobody stares at bodies by the door
            if (map.zoneManager.AllZones.Any(z => z.label == CorpseDumpLabel)) return;
            if (!FindPatch(3, 3, c => !c.Roofed(map) && c.DistanceTo(home) >= 15f, out var o, 28, true)) return;
            var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
            map.zoneManager.RegisterZone(zone);
            for (int x = 0; x < 3; x++) for (int z = 0; z < 3; z++) zone.AddCell(o + new IntVec3(x, 0, z));
            zone.label = CorpseDumpLabel;
            zone.settings.filter.SetDisallowAll();
            zone.settings.filter.SetAllow(ThingCategoryDefOf.CorpsesHumanlike, true);
            if (colonist != null) zone.settings.filter.SetAllow(colonist, false);
            zone.settings.Priority = StoragePriority.Low;
            WriteLog("[corpse] made a corpse dump " + (int)o.DistanceTo(home) + " cells from home for strangers' bodies");
            Remember("made a spot away from home to dump the bodies");
            EnableWork("Hauling");
        }
    }
}
