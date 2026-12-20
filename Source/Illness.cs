using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace AIPawn
{
    // Infections, flu, plague...: a race between the illness and her immunity. The model is told who is winning,
    // and wounds/illness get tended as soon as they need it (an untended bite is how infections start).
    public partial class PawnBrain
    {
        int lastIllTend = -999999;

        IEnumerable<Hediff> Diseases() =>
            pawn?.health?.hediffSet?.hediffs.Where(h => h is HediffWithComps hc && hc.TryGetComp<HediffComp_Immunizable>() != null && !h.FullyImmune())
            ?? Enumerable.Empty<Hediff>();

        void IllnessLines(List<string> list)
        {
            try
            {
                foreach (var h in Diseases())
                {
                    float imm = pawn.health.immunity.GetImmunity(h.def);
                    bool losing = h.Severity >= imm;
                    list.Add(h.LabelCap + ": " + (int)(h.Severity * 100) + "% against your immunity " + (int)(imm * 100) + "%"
                             + (losing ? ". You are LOSING this race: at 100% it KILLS you." : ". Your body is winning, keep it that way.")
                             + " Stay in bed (rest), tend_self whenever it needs it" + (h.IsTended() ? "" : " (it needs tending NOW)")
                             + ", eat. No fights, hunting or errands until it is gone.");
                }
            }
            catch { }
        }

        // every few seconds: wounds or illness waiting for treatment get it now, not after the next chore
        void IllnessCare()
        {
            if (pawn == null || pawn.Dead || pawn.Downed || !pawn.Spawned || pawn.Map == null || dangerActive) return;
            if (pawn.InMentalState || pawn.Drafted || pawn.carryTracker?.CarriedThing != null) return;
            var cur = pawn.CurJobDef;
            if (cur == JobDefOf.TendPatient || cur == JobDefOf.Rescue || cur == JobDefOf.BeatFire) return;
            var lover = Partner();
            if (lover != null && lover.Downed && !lover.InBed()) return; // carrying her lover in comes first
            if (Enemies(pawn.Map, 40f).Count > 0) return;
            bool needs = false;
            try { needs = pawn.health.HasHediffsNeedingTend(false); } catch { }
            if (!needs) return;
            int now = Find.TickManager.TicksGame;
            if (now - lastIllTend < 600) return;
            lastIllTend = now;
            bool ill = Diseases().Any();
            WriteLog("[health] " + (ill ? "illness" : "wounds") + " waiting for treatment: tending now (untended wounds get infected)");
            TryTendSelf();
        }
    }
}
