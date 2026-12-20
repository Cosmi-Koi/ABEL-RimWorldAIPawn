using System;
using RimWorld;
using Verse;

namespace AIPawn
{
    // The player's Schedule tab (sleep / work / recreation hours). The model is told what it says,
    // and when nothing urgent is going on her choice is nudged to match it.
    // Danger, sickness, hunger, wounds, a downed lover and the player's own requests always come first.
    public partial class PawnBrain
    {
        const float SleepTimeTired = 0.75f; // at sleep time she goes to bed below this (about where vanilla pawns can fall asleep)
        string lastScheduleLog;

        static string ScheduleKind(TimeAssignmentDef ta)
        {
            if (ta == null) return null;
            if (ta == TimeAssignmentDefOf.Sleep) return "sleep";
            if (ta == TimeAssignmentDefOf.Work) return "work";
            if (ta == TimeAssignmentDefOf.Joy) return "joy";
            if (ta == TimeAssignmentDefOf.Anything) return "anything";
            if (ta.defName == "Meditate") return "joy"; // Royalty: free time spent on the mind
            return "other"; // blocks added by other mods: left to her
        }

        // what the schedule says this hour: "sleep", "work", "joy", or null when it leaves her free (or the setting is off)
        string ScheduleNow()
        {
            if (AIPawnMod.Settings == null || !AIPawnMod.Settings.followSchedule) return null;
            try
            {
                string k = ScheduleKind(pawn?.timetable?.CurrentAssignment);
                return k == "sleep" || k == "work" || k == "joy" ? k : null;
            }
            catch { return null; }
        }

        static string ScheduleWord(TimeAssignmentDef ta)
        {
            switch (ScheduleKind(ta))
            {
                case "sleep": return "sleep time";
                case "work": return "work time";
                case "joy": return ta.defName == "Meditate" ? "meditation time" : "recreation time";
                case "anything": return "free time (your choice)";
                default: return ta?.label ?? "free time";
            }
        }

        // one line for the prompt: what the player's schedule says now, and when it changes
        string ScheduleLine()
        {
            if (AIPawnMod.Settings == null || !AIPawnMod.Settings.followSchedule) return null;
            try
            {
                var tt = pawn?.timetable;
                if (tt == null || pawn.Map == null) return null;
                int hour = GenLocalDate.HourOfDay(pawn);
                var cur = tt.GetAssignment(hour);
                for (int i = 1; i < 24; i++)
                {
                    int h = (hour + i) % 24;
                    var next = tt.GetAssignment(h);
                    if (next != cur)
                        return "Schedule (set by the player): now " + ScheduleWord(cur) + ", " + ScheduleWord(next) + " from " + h + ":00.";
                }
                return ScheduleKind(cur) == "anything" ? null : "Schedule (set by the player): " + ScheduleWord(cur) + " all day.";
            }
            catch { return null; }
        }

        // the action the schedule wants instead of hers, or null to leave her choice alone.
        // Called from SurvivalOverride after danger, sickness, hunger and wounds have had their say.
        string ScheduleOverride(string action, bool idle, float rest)
        {
            string sched = ScheduleNow();
            if (sched == null || PlayerRequestFresh()) return null;
            var lover = Partner();
            if (lover != null && lover.Downed && !lover.InBed()) return null; // her lover lying on the ground comes before any timetable
            switch (sched)
            {
                case "sleep":
                    // tired at sleep time: bed. Eating, treating wounds, a trader or finding a bed at all can't wait.
                    if (rest < SleepTimeTired && action != "rest" && action != "eat" && action != "tend_self" && action != "trade"
                        && action != "find_shelter" && action != "build_hut")
                        return ScheduleNote(sched, action, "rest");
                    return null;
                case "work":
                    // lying down while not tired, or wandering off to explore, during work time: get to work
                    if ((action == "rest" && rest > 0.3f) || action == "explore")
                        return ScheduleNote(sched, action, "work");
                    return null;
                case "joy":
                    // recreation time: fun instead of idling or chores, until her fun is nearly full. Chatting is fun too.
                    bool chore = idle && action != "chat" && action != "follow" && action != "go_to"
                                 || action == "work" || action == "haul" || action == "chop_wood" || action == "mine" || action == "research"
                                 || action == "build_next" || action == "build_defenses" || action == "make_storage" || action == "grow_food";
                    if (chore && (pawn.needs?.joy?.CurLevelPercentage ?? 1f) < 0.9f && !RecentlyFailed("relax"))
                        return ScheduleNote(sched, action, "relax");
                    return null;
            }
            return null;
        }

        string ScheduleNote(string sched, string from, string to)
        {
            string key = sched + ":" + from + ">" + to;
            if (key != lastScheduleLog)
            {
                lastScheduleLog = key;
                WriteLog("[schedule] " + (sched == "joy" ? "recreation" : sched) + " time: " + to + " instead of " + from);
            }
            return to;
        }

        // asleep in bed at sleep time: nothing to ask the model until she wakes up (saves the GPU, and never wakes her)
        bool SleepingOnSchedule()
        {
            try { return ScheduleNow() == "sleep" && pawn.Spawned && !pawn.Awake() && pawn.InBed(); }
            catch { return false; }
        }
    }
}
