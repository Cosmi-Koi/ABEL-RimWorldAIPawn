using System;
using System.Runtime.CompilerServices;
using RimWorld;
using Verse;

namespace AIPawn
{
    /// <summary>
    /// Safety fix for a crash seen in heavily modded games: RCellFinder.SpotToStandDuringJob is
    /// called with a null region (food sitting where the map has no region), throws
    /// ArgumentNullException('root'), and the whole think tree fails, so the pawn does nothing at all
    /// (no work, no sleep, no food). We only step in when the region is null.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class HarmonyFixes
    {
        static HarmonyFixes()
        {
            try { Apply(); }
            catch (Exception e) { Log.Warning("[AIPawn] safety patch not applied (is Harmony loaded?): " + e.Message); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Apply()
        {
            var target = HarmonyLib.AccessTools.Method(typeof(RCellFinder), "SpotToStandDuringJob");
            if (target == null) { Log.Warning("[AIPawn] safety patch: SpotToStandDuringJob not found, skipped"); return; }
            var h = new HarmonyLib.Harmony("peem.aipawn.localllm");
            h.Patch(target, prefix: new HarmonyLib.HarmonyMethod(typeof(HarmonyFixes), nameof(SpotPrefix)));
            Log.Message("[AIPawn] safety patch applied: SpotToStandDuringJob null region");

            // "Tell her..." button on the AI pawn: the player types what she should do
            var gizmos = HarmonyLib.AccessTools.Method(typeof(Pawn), "GetGizmos");
            if (gizmos != null) h.Patch(gizmos, postfix: new HarmonyLib.HarmonyMethod(typeof(HarmonyFixes), nameof(GizmoPostfix)));
        }

        static void GizmoPostfix(ref System.Collections.Generic.IEnumerable<Gizmo> __result, Pawn __instance)
        {
            try
            {
                var brain = Current.Game?.GetComponent<PawnBrain>();
                if (brain == null || brain.pawn != __instance || __instance.Faction != Faction.OfPlayer || __instance.Dead) return;
                __result = System.Linq.Enumerable.Append(__result, brain.TellGizmo());
            }
            catch { }
        }

        static bool SpotPrefix(Pawn pawn, ref Region targetRegion, ref IntVec3 __result)
        {
            if (targetRegion != null) return true;
            try { targetRegion = pawn?.GetRegion(); } catch { targetRegion = null; }
            if (targetRegion != null) return true;
            __result = pawn != null ? pawn.Position : IntVec3.Invalid; // eat where she stands
            return false;
        }
    }
}
