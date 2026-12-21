using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AIPawn
{
    /// <summary>
    /// The brain. One per game (GameComponents are created automatically by RimWorld).
    /// Collects state, asks the model, turns the JSON answer into vanilla jobs.
    /// Vanilla AI still does pathing, eating when hungry, combat micro, etc.
    /// </summary>
    public partial class PawnBrain : GameComponent
    {
        // ---------- saved state ----------
        public Pawn pawn;
        public List<string> recentActions = new List<string>();  // layer 1: last ~10 actions
        public string currentGoal = "";                          // layer 2: current goal
        List<string> noteKeys = new List<string>();              // layer 3: notes per person (ThingID -> note)
        List<string> noteValues = new List<string>();
        public List<string> diary = new List<string>();          // layer 4: rolling daily diary
        public List<string> todayEvents = new List<string>();
        int lastDayIndex = -1;
        int lastDecisionTick = -999999;
        int lastLogId = -1;
        bool weDrafted;
        bool dangerActive;
        int lastDangerAskTick = -999999;
        int lastFleeTick = -999999;

        // ---------- runtime only ----------
        public string statusLine = "idle";
        string pendingEvent;
        int pendingEventTick;
        Pawn talkTarget;
        int talkUntilTick;
        int lastOwnInteractionTick = -999;
        float lastHealth = 1f;
        bool diaryPending;
        string speech;
        float speechUntil;
        float lastErrorMessageTime = -9999f;
        int failCount;
        int nextAllowedRequestTick;
        public static string testStatus = "";
        static readonly Dictionary<string, string> notes = new Dictionary<string, string>();

        // battle shouts said while shooting (filled by the model on DANGER, fallback list otherwise)
        List<string> battleLines = new List<string>();
        int lastBarkTick = -999999;
        string lastBark;
        const int BarkEveryTicks = 900; // ~15 s at normal speed
        const float MinRealSecondsBetweenDecisions = 25f;
        float lastRequestRealTime = -9999f;
        readonly List<string> recentSaid = new List<string>();

        static readonly string[] FallbackBattleTh =
        {
            "มาดิวะ!", "กินลูกปืนไปซะ!", "ยิงไม่โดนหรอก ไอ้กาก!", "อีกนัดเดียว!", "เชี่ย เยอะชิบ!", "หลบไม่ทันละมึง!", "ไอ้เวร เข้ามาดิ!"
        };
        static readonly string[] FallbackBattleEn =
        {
            "Come on then!", "Eat this!", "Missed me, loser!", "One more shot!", "Damn, there's a lot!", "Too slow!", "Get over here!"
        };

        public static readonly string[] Actions =
        {
            "chat", "go_to", "follow", "wander", "explore", "work", "eat", "rest", "stay", "fight", "flee",
            "equip_weapon", "find_shelter", "build_hut", "build_campfire", "cook", "hunt", "gather_food", "chop_wood", "haul",
            "tend_self", "wear_clothes", "mine", "grow_food", "make_storage", "relax", "loot", "build_next", "build_defenses", "trade", "craft", "research",
            "finish_off", "spare"
        };

        bool combatPickupOnly;
        bool hutPlaced;
        bool campfirePlaced;
        bool growZonePlaced;
        bool storagePlaced;
        bool lampPlaced;
        bool defensesPlaced;
        IntVec3 hutOrigin = IntVec3.Invalid; // south-west corner of her 5x5 hut (door is at +2,0 on the south side)
        IntVec3 homeSpot = IntVec3.Invalid;
        float lastSayRealTime = -9999f;
        const float MinRealSecondsBetweenLines = 90f; // she talks rarely

        const int TicksPerHour = 2500;
        const int TicksPerDay = 60000;

        public PawnBrain(Game game) { }

        public static string LogPath => Path.Combine(GenFilePaths.SaveDataFolderPath, "AIPawn", "speech_log.txt");

        // =====================================================================
        // Save / load
        // =====================================================================
        public override void ExposeData()
        {
            Scribe_References.Look(ref pawn, "aiPawn");
            Scribe_Collections.Look(ref recentActions, "recentActions", LookMode.Value);
            Scribe_Values.Look(ref currentGoal, "currentGoal", "");
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                noteKeys = notes.Keys.ToList();
                noteValues = noteKeys.Select(k => notes[k]).ToList();
            }
            Scribe_Collections.Look(ref noteKeys, "noteKeys", LookMode.Value);
            Scribe_Collections.Look(ref noteValues, "noteValues", LookMode.Value);
            Scribe_Collections.Look(ref diary, "diary", LookMode.Value);
            Scribe_Collections.Look(ref todayEvents, "todayEvents", LookMode.Value);
            Scribe_Values.Look(ref lastDayIndex, "lastDayIndex", -1);
            Scribe_Values.Look(ref lastDecisionTick, "lastDecisionTick", -999999);
            Scribe_Values.Look(ref lastLogId, "lastLogId", -1);
            Scribe_Values.Look(ref weDrafted, "weDrafted", false);
            Scribe_Values.Look(ref hutPlaced, "hutPlaced", false);
            Scribe_Values.Look(ref campfirePlaced, "campfirePlaced", false);
            Scribe_Values.Look(ref growZonePlaced, "growZonePlaced", false);
            Scribe_Values.Look(ref storagePlaced, "storagePlaced", false);
            Scribe_Values.Look(ref lampPlaced, "lampPlaced", false);
            Scribe_Values.Look(ref defensesPlaced, "defensesPlaced", false);
            Scribe_Values.Look(ref pantryPlaced, "pantryPlaced", false);
            Scribe_Values.Look(ref dumpPlaced, "dumpPlaced", false);
            ExposeExpansion();
            Scribe_Values.Look(ref hutOrigin, "hutOrigin", IntVec3.Invalid);
            Scribe_Values.Look(ref homeSpot, "homeSpot", IntVec3.Invalid);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (recentActions == null) recentActions = new List<string>();
                if (diary == null) diary = new List<string>();
                if (todayEvents == null) todayEvents = new List<string>();
                if (currentGoal == null) currentGoal = "";
                notes.Clear();
                if (noteKeys != null && noteValues != null)
                    for (int i = 0; i < Math.Min(noteKeys.Count, noteValues.Count); i++) notes[noteKeys[i]] = noteValues[i];
            }
        }

        public override void StartedNewGame() { notes.Clear(); }
        public override void LoadedGame() { lastDecisionTick = Find.TickManager.TicksGame - 100000; }

        public void ResetMemory()
        {
            recentActions.Clear(); diary.Clear(); todayEvents.Clear(); notes.Clear(); currentGoal = "";
            Messages.Message("AI Pawn: memory cleared.", MessageTypeDefOf.NeutralEvent, false);
        }

        public void SetPawn(Pawn p)
        {
            pawn = p;
            lastHealth = HealthPct();
            if (p != null)
            {
                Messages.Message("AI now controls " + p.LabelShort + ".", p, MessageTypeDefOf.PositiveEvent, false);
                if (AIPawnMod.Settings.keepSkillsMaxed) MaxSkills(false);
                RequestDecision("You just woke up in this place. Look around and decide what to do.");
            }
        }

        public void MaxSkills(bool announce)
        {
            if (pawn?.skills?.skills == null) return;
            foreach (var sk in pawn.skills.skills)
            {
                if (sk.TotallyDisabled) continue;
                if (sk.Level < 20) sk.Level = 20;
                sk.passion = Passion.Major;
            }
            if (announce) Messages.Message(pawn.LabelShort + ": skills set to 20.", pawn, MessageTypeDefOf.PositiveEvent, false);
        }

        // =====================================================================
        // Tick
        // =====================================================================
        public override void GameComponentTick()
        {
            int now = Find.TickManager.TicksGame;
            var s = AIPawnMod.Settings;

            // results can arrive even while AI is off (e.g. the settings test)
            var res = LlmClient.TakeResult();
            if (res != null) HandleResult(res);

            if (!s.aiEnabled) { statusLine = "AI off"; return; }

            if (now % 60 != 0) return;

            if (pawn == null || pawn.Dead || pawn.Destroyed)
            {
                if (pawn != null && pawn.Dead) { statusLine = "her story has ended"; return; }
                AutoPick();
                if (pawn == null) return;
            }
            if (!pawn.Spawned || pawn.Map == null) { statusLine = "not on a map"; return; }
            if (pawn.Downed) { statusLine = "downed"; ClearTalk(); return; }

            // daily jobs
            int day = now / TicksPerDay;
            if (lastDayIndex < 0) lastDayIndex = day;
            if (day != lastDayIndex)
            {
                lastDayIndex = day;
                diaryPending = todayEvents.Count > 0;
                if (s.keepSkillsMaxed) MaxSkills(false);
            }

            if (now % 120 == 0) ScanSocialLog();
            if (now % 240 == 0) SafetyAndEvents(now);
            UpdateTalk(now);
            BattleBark(now);
            CombatMove(now);
            if (now % 30 == 0) FireControl(now);
            if (now % 120 == 60) FireWatch(now);
            if (now % 300 == 120) PartnerImportTick(); // must be a multiple of 60: this part only runs every 60 ticks
            if (now % 180 == 0) PartnerCare(now);
            if (now % 300 == 60) { try { VentHome(); } catch (Exception e) { Log.Warning("[AIPawn] vent home: " + e.Message); } } // also shuts the door fast when danger comes
            if (now % 300 == 180) { try { IllnessCare(); } catch (Exception e) { Log.Warning("[AIPawn] illness care: " + e.Message); } }
            if (!dangerActive) KitchenChain(now);
            if (now % 600 == 0) CancelUnsafeHunts();
            if (pendingTrader != null && now % 60 == 0) TradeTick(now);
            if (!dangerActive && now % 2500 == 1200) MarkLootForSale();

            // ask the model?
            if (LlmClient.Busy || now < nextAllowedRequestTick) return;
            if (diaryPending) { SendDiary(); return; }
            bool timeUp = now - lastDecisionTick >= (int)(s.decideEveryHours * TicksPerHour);
            bool eventReady = pendingEvent != null && now - lastDecisionTick >= 600;
            // at high game speed in-game hours fly by: also wait real seconds between questions (danger can skip ahead sooner)
            bool urgent = pendingEvent != null && (pendingEvent.StartsWith("DANGER") || pendingEvent.StartsWith("HURT") || pendingEvent.StartsWith("PLAYER"));
            float realGap = Time.realtimeSinceStartup - lastRequestRealTime;
            if (realGap < (urgent ? 5f : MinRealSecondsBetweenDecisions)) return;
            if (!urgent && SleepingOnSchedule()) return; // asleep at sleep time: let her sleep, ask again when she wakes
            if (timeUp || eventReady)
            {
                string ev = pendingEvent ?? "Time passed. Decide what to do next.";
                pendingEvent = null;
                SendDecision(ev);
            }
        }

        void AutoPick()
        {
            var map = Find.CurrentMap;
            if (map == null) return;
            var p = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(x => !x.Dead && x.RaceProps.Humanlike);
            if (p != null) SetPawn(p);
        }

        public void RequestDecision(string why)
        {
            pendingEvent = why;
            pendingEventTick = Find.TickManager?.TicksGame ?? 0;
            lastDecisionTick = -999999; // allow immediately
        }

        void AddEvent(string ev)
        {
            // keep the most important event: threats/injuries win over small talk
            if (pendingEvent == null || ev.StartsWith("DANGER") || ev.StartsWith("HURT")) pendingEvent = ev;
        }

        float HealthPct() => pawn?.health?.summaryHealth?.SummaryHealthPercent ?? 1f;

        // =====================================================================
        // Safety & event detection (no model needed)
        // =====================================================================
        void SafetyAndEvents(int now)
        {
            var map = pawn.Map;
            var enemies = Enemies(map, 70f);
            float hp = HealthPct();

            if (hp < lastHealth - 0.08f)
                AddEvent("HURT: you just got hurt. You are now " + Level(hp, "only scratched", "a bit hurt", "badly hurt", "nearly dying") + ".");
            lastHealth = hp;

            try
            {
                var tr = FindTrader(false);
                if (tr != null && tr.thingIDNumber != lastTraderSeenId)
                {
                    lastTraderSeenId = tr.thingIDNumber;
                    AddEvent("TRADER: " + tr.LabelShort + " (" + (tr.TraderKind?.label ?? "trader") + ") is here. You can sell spare loot and buy medicine, food or ammo (trade).");
                }
            }
            catch { }

            if (enemies.Count > 0)
            {
                // hard safety rule: a solo pawn must not die
                if (hp < AIPawnMod.Settings.fleeHealth && now - lastFleeTick > 1200)
                {
                    lastFleeTick = now;
                    DoFlee(enemies, "(auto) low health, running away");
                }
                else if (DeadlyBeasts(enemies) && now - lastFleeTick > 600)
                {
                    // elephants, boars, packs: no fighting, no waiting for the model
                    lastFleeTick = now;
                    DoFlee(enemies, "(auto) running from dangerous animals");
                }
                if (!dangerActive || now - lastDangerAskTick > TicksPerHour)
                {
                    dangerActive = true;
                    lastDangerAskTick = now;
                    AddEvent("DANGER: " + enemies.Count + " hostile(s) on the map, nearest " +
                             (int)enemies.Min(e => e.Position.DistanceTo(pawn.Position)) + " cells away (" +
                             string.Join(", ", enemies.Take(3).Select(e => e.LabelShort)) + ")." +
                             (DeadlyBeasts(enemies) ? " These are angry animals you cannot win against: flee indoors behind a door (they cannot open doors)." : ""));
                }
            }
            else if (dangerActive)
            {
                dangerActive = false;
                if (weDrafted && pawn.drafter != null && pawn.drafter.Drafted) { pawn.drafter.Drafted = false; weDrafted = false; }
                if (pawn.drafter != null) pawn.drafter.FireAtWill = true; // hand it back to the player as it was
                Remember("the danger is over");
                AddEvent("The danger is over.");
            }
        }

        List<Pawn> Enemies(Map map, float range)
        {
            var list = new List<Pawn>();
            foreach (var p in map.mapPawns.AllPawnsSpawned)
            {
                if (p == pawn || p.Dead || p.Downed) continue;
                if (!p.HostileTo(pawn)) continue;
                if (p.Position.DistanceTo(pawn.Position) > range) continue;
                if (Retreating(p)) continue; // running away: no threat, don't chase or shoot them
                list.Add(p);
            }
            return list;
        }

        static FieldInfo fInitiator;
        void ScanSocialLog()
        {
            var log = Find.PlayLog;
            if (log == null) return;
            int maxId = lastLogId;
            foreach (var e in log.AllEntries)
            {
                if (e.LogID <= lastLogId) continue;
                if (e.LogID > maxId) maxId = e.LogID;
                if (!(e is PlayLogEntry_Interaction) || !e.Concerns(pawn)) continue;
                if (lastLogId < 0) continue; // first scan after load: just remember the position
                Pawn other = e.GetConcerns().OfType<Pawn>().FirstOrDefault(p => p != pawn);
                if (other == null) continue;
                Pawn initiator = null;
                try
                {
                    if (fInitiator == null) fInitiator = typeof(PlayLogEntry_Interaction).GetField("initiator", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    initiator = fInitiator?.GetValue(e) as Pawn;
                }
                catch { }
                string text = Clean(e.ToGameStringFromPOV(pawn, false));
                todayEvents.Add(Stamp() + " " + text);
                Trim(todayEvents, 40);
                bool theyStarted = initiator != null ? initiator != pawn : Find.TickManager.TicksGame - lastOwnInteractionTick > 300;
                if (theyStarted && !other.HostileTo(pawn))
                    AddEvent("SOCIAL: " + other.LabelShort + " interacted with you: \"" + text + "\"");
            }
            lastLogId = maxId < 0 ? 0 : maxId;
        }

        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            // strip rich-text tags like <color=...>
            var sb = new StringBuilder();
            bool tag = false;
            foreach (char c in s) { if (c == '<') tag = true; else if (c == '>') tag = false; else if (!tag) sb.Append(c); }
            return sb.ToString().Trim();
        }

        // =====================================================================
        // Prompt
        // =====================================================================
        // the player's own character lives next to the speech log, outside the mod folder,
        // so downloading a new version of the mod never wipes it. Without one, the mod's personality.txt (Abel) is used.
        public const int PersonalityMaxChars = 8000;
        public static string UserPersonalityPath => Path.Combine(GenFilePaths.SaveDataFolderPath, "AIPawn", "personality.txt");
        public static string ModPersonalityPath => Path.Combine(AIPawnMod.RootDir, "personality.txt");
        public static string ActivePersonalityPath => File.Exists(UserPersonalityPath) ? UserPersonalityPath : ModPersonalityPath;

        string ReadPersonality()
        {
            try
            {
                string path = ActivePersonalityPath;
                if (File.Exists(path))
                {
                    string t = File.ReadAllText(path, Encoding.UTF8).Trim();
                    if (t.Length > PersonalityMaxChars) t = t.Substring(0, PersonalityMaxChars);
                    if (t.Length > 0) return t;
                }
            }
            catch (Exception e) { Log.Warning("[AIPawn] cannot read the personality file: " + e.Message); }
            return "A curious, friendly young woman.";
        }

        string SystemPrompt()
        {
            var s = AIPawnMod.Settings;
            return
"You are roleplaying ONE character living inside the game RimWorld. You control only her choices and her words.\n" +
"Stay in character. You are not an assistant. Never mention AI, models, prompts or the game's code.\n" +
"Each turn you get your personality, memory, situation and nearby people, then choose ONE action.\n" +
"Allowed actions:\n" +
"- chat: walk to a person and talk with them (target = their name)\n" +
"- go_to: walk over to a person (target = name)\n" +
"- follow: tag along behind a person for a while (target = name)\n" +
"- wander: stroll around nearby\n" +
"- explore: walk to a random far spot on the map\n" +
"- work: do your normal jobs for a while (cook, build, haul, grow, hunt; you also eat on your own)\n" +
"- eat: go find food and eat now\n" +
"- rest: sleep or lie down (bed if you have one)\n" +
"- stay: stay where you are for a bit\n" +
"- fight: fight the enemies (only when there is danger)\n" +
"- flee: run away from danger\n" +
"- equip_weapon: go pick up the best weapon lying around (do this if you have no weapon or a bad one)\n" +
"- find_shelter: find a bed or a roofed place to live and claim it as yours\n" +
"- build_hut: plan and build your own small wooden hut with a door and a bed (once, if you have no home)\n" +
"- build_campfire: build a campfire to cook on (once)\n" +
"- cook: cook meals at your campfire or stove\n" +
"- hunt: hunt a nearby wild animal for meat\n" +
"- gather_food: harvest berries and crops nearby\n" +
"- chop_wood: cut down nearby trees for wood (needed for building)\n" +
"- haul: carry items and loot back home\n" +
"- tend_self: treat your own wounds\n" +
"- finish_off: kill an ENEMY who lies DOWNED near you (target = name). Your call, your conscience.\n" +
"- spare: patch up a DOWNED ENEMY's wounds where they lie instead of killing them (target = name); they may limp off later\n" +
"- wear_clothes: put on clothes or armor lying around\n" +
"- mine: dig nearby rock and ore for stone and metal\n" +
"- grow_food: make a small field near home and plant food (once)\n" +
"- make_storage: make a storage area near home so things get hauled there (once)\n" +
"- relax: take a break and have some fun when bored\n" +
"- build_next: build the next part of your base (hut -> campfire -> lamp -> defenses)\n" +
"- build_defenses: put sandbags/barricades in front of your hut to shoot from behind\n" +
"- trade: walk to a trader on the map, sell spare loot (guns, clothes, leather, gold) for silver and buy medicine, food or ammo\n" +
"- craft: make clothes for yourself at a crafting spot or tailoring bench (a warm parka when it's cold)\n" +
"- research: sit at the research bench and study the current project (new buildings, food, medicine, guns)\n" +
"- loot: grab useful loot lying around (silver, medicine, food, gear) and strip dead enemies\n" +
"Eating, sleeping when exhausted and treating wounds happen automatically.\n" +
"Answer with ONE JSON object only, no other text:\n" +
"{\"think\":\"<FIRST, one or two short sentences: what is my biggest problem right now and which action fixes it>\",\"action\":\"<one action that matches your thinking>\",\"target\":\"<name or empty>\",\"say\":\"<what you say out loud (one or two natural sentences), or empty most of the time>\"," +
"\"goal\":\"<your current goal in a few words, or empty to keep it>\",\"note\":\"<one short note about the target person, or empty>\"," +
"\"battle_lines\":\"<ONLY when there is DANGER: 5 different very short shouts you yell while shooting, separated by |, else empty>\"}\n" +
"Write \"say\", \"note\" and \"battle_lines\" in " + s.speechLanguage + ". Keep \"say\" short, natural and in your own voice.\n" +
"Only use names from the 'People near you' list as target. If nobody is nearby, never choose chat, go_to or follow.\n" +
"When hungry choose eat. When nothing special is happening choose something useful: work, hunt, gather_food, chop_wood, build_hut, cook.\n" +
"If a Schedule is shown, it is the player's wish: sleep time -> rest when tired, work time -> useful work, recreation time -> relax or chat. Danger, hunger and wounds come first.\n" +
"Talk rarely: leave \"say\" empty most turns. Never say numbers or percentages out loud; talk like a real person.\n" +
"Think briefly inside \"think\", then make sure \"action\" is exactly the action your thinking chose. No text outside the JSON.";
            // (kept identical every turn so the server can reuse its prompt cache = faster answers)
        }

        string Pct(float f) => Mathf.RoundToInt(f * 100f) + "%";

        string Need(Need n) => n == null ? "-" : Pct(n.CurLevelPercentage);

        string UserPrompt(string ev, List<Pawn> people)
        {
            var map = pawn.Map;
            var sb = new StringBuilder();
            sb.AppendLine("## Your personality");
            sb.AppendLine(ReadPersonality());
            sb.AppendLine();
            sb.AppendLine("## Memory");
            sb.AppendLine("Current goal: " + (string.IsNullOrEmpty(currentGoal) ? "(none yet)" : currentGoal));
            if (diary.Count > 0)
            {
                sb.AppendLine("Diary (past days):");
                foreach (var d in diary) sb.AppendLine("- " + d);
            }
            if (recentActions.Count > 0)
            {
                sb.AppendLine("Recent actions (oldest first):");
                foreach (var a in recentActions) sb.AppendLine("- " + a);
            }
            sb.AppendLine();
            sb.AppendLine("## You");
            sb.AppendLine("Name: " + pawn.LabelShort + ", " + pawn.gender.ToString().ToLower() + ", age " + pawn.ageTracker.AgeBiologicalYears);
            // described in words so she never says numbers out loud
            sb.AppendLine("Health: " + Level(HealthPct(), "fine", "a bit hurt", "badly hurt", "nearly dying") +
                          ", mood: " + Level(pawn.needs?.mood?.CurLevelPercentage ?? 1f, "great", "okay", "bad", "awful") +
                          ", hunger: " + HungerWord(pawn.needs?.food?.CurLevelPercentage ?? 1f) +
                          ", energy: " + Level(pawn.needs?.rest?.CurLevelPercentage ?? 1f, "rested", "okay", "tired", "exhausted") +
                          ", fun: " + Level(pawn.needs?.joy?.CurLevelPercentage ?? 1f, "entertained", "okay", "bored", "very bored"));
            var hurts = pawn.health?.hediffSet?.hediffs?.Where(h => h.Visible).Take(4).Select(h => h.LabelCap.ToString()).ToList();
            if (hurts != null && hurts.Count > 0) sb.AppendLine("Conditions: " + string.Join(", ", hurts));
            if (pawn.equipment?.Primary != null) sb.AppendLine("Weapon: " + pawn.equipment.Primary.LabelShort);
            string doing = null;
            try { doing = pawn.jobs?.curDriver?.GetReport(); } catch { }
            if (!string.IsNullOrEmpty(doing)) sb.AppendLine("Doing now: " + Clean(doing));
            if (pawn.Drafted) sb.AppendLine("You are in fighting stance.");
            sb.AppendLine();
            sb.AppendLine("## World");
            sb.AppendLine("Day " + (Find.TickManager.TicksGame / TicksPerDay + 1) + ", " + GenLocalDate.HourOfDay(map) + ":00, " +
                          GenLocalDate.Season(map).Label() + ", weather " + map.weatherManager.curWeather.label +
                          ", outside " + Mathf.RoundToInt(map.mapTemperature.OutdoorTemp) + "C");
            var schedule = ScheduleLine();
            if (schedule != null) sb.AppendLine(schedule);
            sb.AppendLine();
            sb.AppendLine("## Your situation");
            try { foreach (var line in SituationLines()) sb.AppendLine("- " + line); } catch { }
            sb.AppendLine();
            sb.AppendLine("## People near you");
            if (people.Count == 0) sb.AppendLine("(nobody nearby)");
            foreach (var p in people)
            {
                string line = "- " + p.LabelShort + " (" + p.gender.ToString().ToLower() + ", " + p.ageTracker.AgeBiologicalYears + "y, " +
                              (p.Faction == null ? "no faction" : p.Faction == pawn.Faction ? "your group" : p.Faction.Name) +
                              ", " + (int)p.Position.DistanceTo(pawn.Position) + " cells away";
                if (p.HostileTo(pawn)) line += ", HOSTILE";
                if (p.Downed) line += ", DOWNED (lying wounded, can't fight)";
                try
                {
                    if (pawn.relations != null && p.RaceProps.Humanlike) line += ", you like them " + pawn.relations.OpinionOf(p);
                }
                catch { }
                string pd = null;
                try { pd = p.jobs?.curDriver?.GetReport(); } catch { }
                if (!string.IsNullOrEmpty(pd)) line += ", " + Clean(pd);
                line += ")";
                if (notes.TryGetValue(p.ThingID, out var note)) line += " Your note: " + note;
                sb.AppendLine(line);
            }
            sb.AppendLine();
            PlayerRequestSection(sb);
            sb.AppendLine("## What just happened");
            sb.AppendLine(ev);
            sb.AppendLine();
            sb.Append("Reply with the JSON object only.");
            return sb.ToString();
        }

        // what is around her, in plain words, so the model can make sensible survival choices
        List<string> SituationLines()
        {
            var map = pawn.Map;
            var list = new List<string>();
            var weapon = pawn.equipment?.Primary;
            if (weapon == null)
            {
                list.Add("You are unarmed.");
                int weapons = map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon)
                    .Count(t => t.Spawned && t.Position.DistanceTo(pawn.Position) < 80f);
                if (weapons > 0) list.Add(weapons + " weapon(s) lying around you could pick up (equip_weapon).");
            }
            else
            {
                // armed: only offer equip_weapon when something clearly better can really be reached
                var better = BestWeaponAround(9999f);
                int rounds = RoundsFor(weapon);
                string ammoNote = rounds < 0 ? "" : rounds == 0 ? " It has NO ammo left and there is none around: it can't shoot."
                                : rounds < 30 ? " Only " + rounds + " rounds of ammo left." : " Ammo: about " + rounds + " rounds.";
                list.Add("You carry " + weapon.LabelShort + "." + ammoNote + (better != null
                    ? " A better weapon lies around: " + better.LabelShort + " (equip_weapon)."
                    : rounds == 0 ? " No usable weapon lies around either, so equip_weapon won't help: avoid fights or trade for ammo."
                    : " Nothing better lies around, so you are armed: do NOT pick equip_weapon."));
            }
            list.Add(pawn.ownership?.OwnedBed != null ? "You have your own bed." : "You have no bed or home." +
                     (hutPlaced ? " Your hut is planned; keep working to build it." : " Consider find_shelter or build_hut."));
            list.Add(pawn.Position.Roofed(map) ? "You are under a roof." : "You are outside, no roof.");
            int food = map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree)
                .Count(t => t.Spawned && t.Position.DistanceTo(pawn.Position) < 60f && t.def.IsNutritionGivingIngestible);
            list.Add(food > 0 ? "There is food lying nearby." : "No food nearby: hunt, gather_food or cook.");
            try
            {
                int carc = AnimalCarcasses().Count, rawU = RawFoodUnits(), meals = MealsReady();
                if (carc > 0) list.Add("A fresh animal carcass is waiting: it must be butchered at a butcher spot first, then cooked (cook).");
                if (rawU >= 10) list.Add("You have raw meat/vegetables: cook them into meals at the campfire (cook).");
                list.Add(meals > 0 ? "You have cooked meals ready." : "You have no cooked meals.");
                if (pantryPlaced) list.Add("Your food and medicine are kept inside your home (pantry).");
                float days = FoodDays();
                list.Add(days > 5f ? "Plenty of food stored: do NOT hunt now, extra meat would rot. Cook it or sell it."
                       : days > 2f ? "Enough food stored for a few days."
                       : "Food stock is running low: hunt or gather soon.");
                int silver = SilverOwned(), sell = SellableCount();
                list.Add("Money: " + (silver == 0 ? "no silver" : silver < 100 ? "a little silver" : silver < 500 ? "some silver" : "plenty of silver") +
                         (sell > 0 ? ", plus spare loot you could sell" : "") + ".");
                var tr = FindTrader(false);
                if (tr != null) list.Add("A trader is here (" + (tr.TraderKind?.label ?? "trader") + "): " +
                                         (RecentlyFailed("trade") ? "you already checked, nothing to trade right now. Do something else."
                                          : sell > 0 || silver >= 60 ? "sell your spare loot and buy what you need (trade)." : "but you have nothing to sell or pay with."));
                else if (silver < 100) list.Add("To earn silver: loot dead raiders, keep hunting (leather sells), mine gold, then sell to the next trader.");
                ExpansionSituation(list);
            }
            catch { }
            int berries = map.listerThings.ThingsInGroup(ThingRequestGroup.HarvestablePlant)
                .Count(t => t is Plant p && p.HarvestableNow && !p.def.plant.IsTree && p.def.plant.harvestedThingDef != null &&
                            p.def.plant.harvestedThingDef.IsNutritionGivingIngestible && t.Position.DistanceTo(pawn.Position) < 60f);
            if (berries > 0) list.Add("Edible plants ready to harvest nearby (gather_food).");
            int trees = map.listerThings.ThingsInGroup(ThingRequestGroup.HarvestablePlant)
                .Count(t => t is Plant p && p.def.plant.IsTree && t.Position.DistanceTo(pawn.Position) < 60f);
            if (trees > 0) list.Add("Trees nearby for wood (chop_wood).");
            var animals = map.mapPawns.AllPawnsSpawned.Where(p => p.RaceProps.Animal && p.Faction == null && !p.Dead && !p.Downed &&
                                                                  p.Position.DistanceTo(pawn.Position) < 80f).ToList();
            var safe = animals.Where(IsSafePrey).Select(p => p.LabelShort).Distinct().Take(4).ToList();
            var danger = animals.Where(p => !IsSafePrey(p) && (p.RaceProps.predator || p.kindDef.combatPower > 60f || p.RaceProps.manhunterOnDamageChance > 0.05f))
                                .Select(p => p.LabelShort).Distinct().Take(4).ToList();
            bool gun = pawn.equipment?.Primary != null && pawn.equipment.Primary.def.IsRangedWeapon;
            if (safe.Count > 0) list.Add("Safe animals to hunt nearby: " + string.Join(", ", safe) + (gun ? " (hunt)." : " (need a gun first)."));
            if (danger.Count > 0) list.Add("DANGEROUS animals nearby, do NOT hunt or go near: " + string.Join(", ", danger) + ".");
            list.Add(campfirePlaced || AnyCookingSpot() ? "You have a place to cook." : "You have no campfire to cook on (build_campfire).");
            bool needsTend = false;
            try { needsTend = pawn.health?.HasHediffsNeedingTend(false) ?? false; } catch { }
            if (needsTend) list.Add("You have untreated wounds (tend_self).");
            DownedEnemyLines(list);
            IllnessLines(list);
            OreLines(list);
            TemperatureLines(list);
            list.Add("Your base: " + (hutPlaced ? "hut planned/built" : "no hut") + ", " + (campfirePlaced || AnyCookingSpot() ? "campfire" : "no campfire") + ", " + (lampPlaced ? "lamp" : "no lamp") + ", " + (defensesPlaced ? "sandbag cover" : "no defenses") + (hutPlaced && (!lampPlaced || !defensesPlaced) ? " (build_next)" : "") + ".");
            int wood = map.listerThings.ThingsOfDef(ThingDefOf.WoodLog).Sum(t => t.stackCount);
            list.Add("Wood on the map: " + (wood < 60 ? "very little (chop_wood)" : wood < 200 ? "some" : "plenty") + ".");
            list.Add(storagePlaced ? "You have a storage area." : "You have no storage area (make_storage).");
            list.Add(growZonePlaced ? "You have a food field." : "You have no food field (grow_food).");
            return list;
        }

        // temperature in plain words: what she feels where she stands, when it gets dangerous, and what really helps.
        // A small model reads "barely dressed" as "cold" even at 29C, so heat and clothes are spelled out.
        void TemperatureLines(List<string> list)
        {
            var map = pawn.Map;
            int R(float f) => Mathf.RoundToInt(f);
            float min = pawn.GetStatValue(StatDefOf.ComfyTemperatureMin), max = pawn.GetStatValue(StatDefOf.ComfyTemperatureMax);
            float here = pawn.AmbientTemperature;
            bool indoors = !pawn.Position.UsesOutdoorTemperature(map);
            string at = R(here) + "C " + (indoors ? "in here" : "out here");
            bool hot = here > max, cold = here < min;
            if (here > max + 10f)
                list.Add("DANGEROUSLY HOT: " + at + ", heatstroke starts above " + R(max + 10f) + "C. Get into a roofed room or shade now.");
            else if (hot)
            {
                // only name the fixes she can really use right now
                bool sunGear = (DefDatabase<RecipeDef>.GetNamedSilentFail("Make_Apparel_Duster")?.AvailableNow ?? false)
                            || (DefDatabase<RecipeDef>.GetNamedSilentFail("Make_Apparel_CowboyHat")?.AvailableNow ?? false);
                bool coolerOk = Def("PassiveCooler")?.IsResearchFinished ?? false;
                list.Add("Too warm for comfort: " + at + " (comfortable up to " + R(max) + "C), but not dangerous below " + R(max + 10f) + "C. " +
                         "Warm clothes make it WORSE." + (sunGear ? " A duster or a cowboy hat helps (craft)." : "") +
                         " Shade or a roof cools you" + (coolerOk ? ", a passive cooler at home too." : "; researching the passive cooler would help later."));
            }
            else if (here < min - 10f)
                list.Add("DANGEROUSLY COLD: " + at + ", hypothermia starts below " + R(min - 10f) + "C. Put on warm clothes, get under a roof, near a fire.");
            else if (cold)
                list.Add("Chilly: " + at + " (comfortable from " + R(min) + "C), not dangerous above " + R(min - 10f) + "C. Warm clothes, a roof or a fire help.");
            else
                list.Add("The temperature is fine for you: " + at + " (comfortable " + R(min) + " to " + R(max) + "C).");

            // clothes: being naked hurts her mood, not her health; only cold makes warm clothes matter
            var app = pawn.apparel;
            if (app == null) return;
            bool nudist = pawn.story?.traits?.HasTrait(TraitDefOf.Nudist) ?? false;
            bool around = FindApparel() != null;
            if (nudist)
                list.Add("You are a nudist: you like being naked. Only put clothes on against real cold.");
            else if (app.PsychologicallyNude)
                list.Add("You are naked: that sours your mood (not your health). A shirt and pants fix it" + (hot ? ", nothing warm in this heat" : "") +
                         (around ? " (wear_clothes)." : " (craft)."));
            else if (cold && app.WornApparelCount < 3)
                list.Add("You are lightly dressed for this cold: warmer clothes help" + (around ? " (wear_clothes)." : " (craft)."));
        }

        List<Pawn> NearbyPeople()
        {
            return pawn.Map.mapPawns.AllPawnsSpawned
                .Where(p => p != pawn && !p.Dead && p.RaceProps.Humanlike && p.Position.DistanceTo(pawn.Position) < 45f)
                .OrderBy(p => p.Position.DistanceTo(pawn.Position))
                .Take(5).ToList();
        }

        // =====================================================================
        // Requests
        // =====================================================================
        List<Pawn> lastPeople = new List<Pawn>();
        string lastEvent;

        void SendDecision(string ev)
        {
            lastPeople = NearbyPeople();
            lastEvent = ev;
            string sys = SystemPrompt();
            string user = UserPrompt(ev, lastPeople);
            if (LlmClient.Send("decide", sys, user, AIPawnMod.Settings.disableThinking ? 600 : 2500))
            {
                lastDecisionTick = Find.TickManager.TicksGame;
                lastRequestRealTime = Time.realtimeSinceStartup;
                statusLine = "thinking...";
                if (AIPawnMod.Settings.debugLog) WriteLog("PROMPT\n" + user);
            }
        }

        void SendDiary()
        {
            diaryPending = false;
            string sys = "You write a very short diary entry for a RimWorld character, in first person, in " +
                         AIPawnMod.Settings.speechLanguage + ". Reply with JSON only: {\"diary\":\"<1-2 sentences, max 160 characters>\"}";
            string user = "Personality:\n" + ReadPersonality() + "\n\nWhat happened today:\n- " + string.Join("\n- ", todayEvents.Concat(recentActions).Take(40)) +
                          "\n\nCurrent goal: " + currentGoal + "\nReply with the JSON object only.";
            if (LlmClient.Send("diary", sys, user, AIPawnMod.Settings.disableThinking ? 400 : 2500)) statusLine = "writing diary...";
            else diaryPending = true;
        }

        public static void StartTest()
        {
            testStatus = "waiting for the model... / รอโมเดลตอบ...";
            bool ok = LlmClient.Send("test", "Reply with JSON only.",
                "Say hello in " + AIPawnMod.Settings.speechLanguage + " as JSON: {\"say\":\"...\"}", AIPawnMod.Settings.disableThinking ? 200 : 2500);
            if (!ok) testStatus = "busy, try again in a moment / กำลังทำงานอยู่ ลองใหม่อีกที";
        }

        public static void ApplyTest(LlmResult r)
        {
            if (!r.ok) { testStatus = "FAILED / ล้มเหลว: " + r.error; return; }
            var d = MiniJson.ExtractObject(r.text);
            string said = d != null ? MiniJson.GetString(d, "say") : r.text;
            if (said.Length > 80) said = said.Substring(0, 80);
            testStatus = "OK (" + r.seconds.ToString("0.0") + "s): " + said;
        }

        // =====================================================================
        // Results
        // =====================================================================
        void HandleResult(LlmResult r)
        {
                        var s = AIPawnMod.Settings;
            if (!r.ok)
            {
                failCount++;
                statusLine = "model error: " + r.error;
                Log.Warning("[AIPawn] model request failed: " + r.error);
                // back off: 1, 2, 4 ... in-game hours (max 8)
                nextAllowedRequestTick = Find.TickManager.TicksGame + TicksPerHour * Math.Min(8, 1 << Math.Min(3, failCount - 1));
                if (Time.realtimeSinceStartup - lastErrorMessageTime > 300f)
                {
                    lastErrorMessageTime = Time.realtimeSinceStartup;
                    Messages.Message("AI Pawn: cannot reach the model (" + r.error + "). She will act on her own until it works.",
                        MessageTypeDefOf.RejectInput, false);
                }
                if (r.kind == "diary") diaryPending = false;
                if (r.kind == "decide" && pendingEvent == null && lastEvent != null && lastEvent.StartsWith("DANGER")) FallbackDanger();
                return;
            }
            failCount = 0;
            if (s.debugLog) WriteLog("REPLY (" + r.seconds.ToString("0.0") + "s)\n" + r.text);
            var d = MiniJson.ExtractObject(r.text);
            if (r.kind == "diary")
            {
                string entry = d != null ? MiniJson.GetString(d, "diary") : "";
                if (entry.Length > 0)
                {
                    entry = Cut(entry, 200);
                    diary.Add("Day " + (Find.TickManager.TicksGame / TicksPerDay) + ": " + entry);
                    Trim(diary, 7);
                    WriteLog("[diary] " + entry);
                }
                todayEvents.Clear();
                statusLine = "diary written";
                return;
            }
            if (d == null && r.kind == "decide") d = SalvageFromThinking(r.text);
            if (d == null)
            {
                statusLine = "model gave no JSON";
                Log.Warning("[AIPawn] could not read JSON from model: " + Cut(r.text, 200));
                return;
            }
            if (pawn == null || !pawn.Spawned || pawn.Dead || pawn.Downed) return;
            Execute(d, r.seconds);
        }

        void FallbackDanger()
        {
            var en = Enemies(pawn.Map, 70f);
            if (en.Count == 0) return;
            if (HealthPct() > 0.6f) DoFight("(auto) fighting back");
            else DoFlee(en, "(auto) running away");
        }

        // =====================================================================
        // Actions
        // =====================================================================
        Pawn FindTarget(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            name = name.Trim();
            var pool = lastPeople.Where(p => p != null && p.Spawned && !p.Dead && p.Map == pawn.Map).ToList();
            foreach (var p in pool) if (string.Equals(p.LabelShort, name, StringComparison.OrdinalIgnoreCase)) return p;
            foreach (var p in pool)
            {
                string full = p.Name?.ToStringFull ?? p.LabelShort;
                if (full.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf(p.LabelShort, StringComparison.OrdinalIgnoreCase) >= 0) return p;
            }
            return null;
        }

        void Execute(Dictionary<string, object> d, double secs)
        {
            string action = MiniJson.GetString(d, "action").Trim().ToLowerInvariant().Replace(" ", "_");
            string targetName = MiniJson.GetString(d, "target");
            string say = Cut(MiniJson.GetString(d, "say").Trim().Trim('"'), 160);
            string goal = Cut(MiniJson.GetString(d, "goal").Trim(), 100);
            string note = Cut(MiniJson.GetString(d, "note").Trim(), 120);
            Pawn target = FindTarget(targetName);

            // nobody valid to talk to -> do something useful instead of wandering around
            if (!Actions.Contains(action)) action = target != null ? "go_to" : "work";
            if ((action == "chat" || action == "go_to" || action == "follow") && target == null) action = "work";
            string modelChoice = action;
            action = SurvivalOverride(action);
            if (action != modelChoice)
            {
                WriteLog("[autopilot] model chose " + modelChoice + " -> " + action);
                // her line was about what the model wanted ("I'm starving, gonna eat"), which she is not doing now
                if (modelChoice == "eat" || modelChoice == "rest") say = "";
            }

            // during a fight: no errands. Only fight, flee or treat wounds; if she is unarmed she may grab a gun that is very close.
            var nearEnemies = Enemies(pawn.Map, 70f);
            if (nearEnemies.Count > 0)
            {
                float closest = nearEnemies.Min(e => e.Position.DistanceTo(pawn.Position));
                bool lowHp = HealthPct() < AIPawnMod.Settings.fleeHealth;
                // treating wounds with an enemy close by = getting shot while bandaging: run first, bandage later
                if (action == "tend_self" && (lowHp || closest < 40f)) action = "flee";
                if (action == "fight" && lowHp) action = "flee";
                if (DeadlyBeasts(nearEnemies))
                {
                    if (CanFightBeasts(nearEnemies))
                    {
                        // armed, healthy and they're not on top of her: shoot them from range (CombatMove keeps the distance)
                        if (action != "fight" && !lowHp)
                        {
                            WriteLog("[combat] dangerous animals, but she can take them from range: model chose " + action + " -> fight");
                            action = "fight";
                        }
                    }
                    else if (action != "flee")
                    {
                        WriteLog("[combat] dangerous animals: model chose " + action + " -> flee");
                        action = "flee";
                    }
                }
                if (action != "fight" && action != "flee" && action != "tend_self")
                {
                    bool unarmed = pawn.equipment?.Primary == null;
                    if (action == "equip_weapon" && unarmed) combatPickupOnly = true;
                    else action = HealthPct() > AIPawnMod.Settings.fleeHealth + 0.15f ? "fight" : "flee";
                }
            }

            string bl = MiniJson.GetString(d, "battle_lines");
            if (!string.IsNullOrWhiteSpace(bl))
            {
                var lines = bl.Split('|').Select(x => Cut(x.Trim().Trim('"'), 60)).Where(x => x.Length > 0).Take(8).ToList();
                if (lines.Count > 0) battleLines = lines;
            }
            if (goal.Length > 0) currentGoal = goal;
            if (note.Length > 0 && target != null) notes[target.ThingID] = target.LabelShort + ": " + note;

            // carrying someone to bed or patching them up: finish that first (no enemies near, not starving)
            var curDef = pawn.CurJobDef;
            bool finishing = curDef == JobDefOf.AttackMelee && (pawn.CurJob?.killIncappedTarget ?? false) && (pawn.CurJob.targetA.Thing as Pawn)?.Downed == true;
            bool caring = nearEnemies.Count == 0 && (curDef == JobDefOf.Rescue || curDef == JobDefOf.TendPatient || finishing)
                          && !(pawn.needs?.food?.Starving ?? false) && action != "flee" && action != "fight";
            bool done;
            if (caring)
            {
                var who = pawn.CurJob.targetA.Thing as Pawn;
                string verb = curDef == JobDefOf.Rescue ? "carrying" : finishing ? "finishing off" : "tending";
                WriteLog("[care] busy " + verb + " " + (who?.LabelShort ?? "someone") + ": " + action + " can wait");
                action = (curDef == JobDefOf.Rescue ? "carry " : finishing ? "finish_off " : "tend ") + (who?.LabelShort ?? "");
                done = true;
            }
            else
            {
                try { done = Do(action, target); }
                catch (Exception e)
                {
                    Log.Warning("[AIPawn] action " + action + " failed: " + e.Message);
                    done = false;
                }
            }

            // the action was impossible (e.g. no weapon on the map): remember that for a while and do the next useful thing
            for (int retry = 0; !done && retry < 3; retry++)
            {
                failedUntil[action] = Find.TickManager.TicksGame + TicksPerHour * 6;
                string next = SurvivalOverride("wander");
                if (next == action || failedUntil.TryGetValue(next, out int until) && until > Find.TickManager.TicksGame) next = "work";
                WriteLog("[could not] " + action + " -> trying " + next);
                action = next;
                try { done = Do(action, null); } catch { done = false; }
                if (action == "work") break;
            }

            // talk rarely: outside danger, at most one line every MinRealSecondsBetweenLines real seconds
            bool urgentNow = lastEvent != null && (lastEvent.StartsWith("DANGER") || lastEvent.StartsWith("HURT") || lastEvent.StartsWith("SOCIAL"));
            if (say.Length > 0 && !urgentNow && Time.realtimeSinceStartup - lastSayRealTime < MinRealSecondsBetweenLines) say = "";
            // never repeat a line she said recently
            if (say.Length > 0)
            {
                string key = say.Trim().TrimEnd('.', '!', '?').ToLowerInvariant();
                if (recentSaid.Contains(key)) say = "";
                else { recentSaid.Add(key); Trim(recentSaid, 8); }
            }
            if (say.Length > 0) Say(say);
            string think = Cut(MiniJson.GetString(d, "think").Trim(), 240);
            if (think.Length > 0) WriteLog("[think] " + think);
            WriteLog("[did] " + action + (target != null ? " " + target.LabelShort : "") + (done ? "" : " (could not)") +
                     "  food " + Need(pawn.needs?.food) + ", energy " + Need(pawn.needs?.rest) + "  (answer " + secs.ToString("0.0") + "s)");
            string entry = action + (target != null ? " " + target.LabelShort : "") + (say.Length > 0 ? " — said \"" + say + "\"" : "") + (done ? "" : " (could not)");
            if (lastEvent != null && (lastEvent.StartsWith("DANGER") || lastEvent.StartsWith("HURT") || lastEvent.StartsWith("SOCIAL")))
                entry = "[" + Cut(lastEvent, 60) + "] " + entry;
            Remember(entry);
            statusLine = "did: " + action + (target != null ? " " + target.LabelShort : "") + " (" + secs.ToString("0") + "s)";
        }

        bool Do(string action, Pawn target)
        {
            if (action != "fight" && weDrafted && pawn.drafter != null && pawn.drafter.Drafted)
            {
                pawn.drafter.Drafted = false;
                weDrafted = false;
            }
            switch (action)
            {
                case "chat":
                    talkTarget = target;
                    talkUntilTick = Find.TickManager.TicksGame + TicksPerHour;
                    if (target != null && target == Partner()) lastPartnerChatTick = Find.TickManager.TicksGame;
                    return Order(JobMaker.MakeJob(JobDefOf.Goto, target.Position));
                case "go_to":
                    return Order(JobMaker.MakeJob(JobDefOf.Goto, target.Position));
                case "follow":
                {
                    var j = JobMaker.MakeJob(JobDefOf.FollowClose, target);
                    j.expiryInterval = TicksPerHour;
                    j.checkOverrideOnExpire = true;
                    j.followRadius = 4f;
                    return Order(j);
                }
                case "wander":
                {
                    if (TryRandomCell(pawn.Position, 15, out var c)) return Order(JobMaker.MakeJob(JobDefOf.GotoWander, c));
                    return false;
                }
                case "explore":
                {
                    for (int i = 0; i < 30; i++)
                    {
                        var c = CellFinder.RandomCell(pawn.Map);
                        if (GoodCell(c)) return Order(JobMaker.MakeJob(JobDefOf.GotoWander, c));
                    }
                    return false;
                }
                case "work":
                    if (pawn.jobs?.curJob != null && pawn.jobs.curJob.playerForced) pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, true);
                    return true; // vanilla work scheduler takes over
                case "eat":
                    return TryEat();
                case "equip_weapon":
                {
                    bool near = combatPickupOnly; combatPickupOnly = false;
                    return near ? TryEquipWeapon(15f) : TryEquipWeapon();
                }
                case "find_shelter":
                    return TryFindShelter();
                case "build_hut":
                    return TryBuildHut();
                case "build_campfire":
                    return TryBuildCampfire();
                case "cook":
                    return TryCook();
                case "hunt":
                    return TryHunt();
                case "gather_food":
                    return TryGather();
                case "chop_wood":
                    return TryChopWood(8);
                case "haul":
                    EnableWork("Hauling", "BasicWorker");
                    if (!storagePlaced) TryMakeStorage();
                    return ReleaseToVanilla();
                case "tend_self":
                    return TryTendSelf();
                case "finish_off":
                    return TryFinishOff(target);
                case "spare":
                    return TrySpare(target);
                case "wear_clothes":
                    return TryWearClothes();
                case "mine":
                    return TryMine(8);
                case "grow_food":
                    return TryGrowFood();
                case "make_storage":
                    return TryMakeStorage();
                case "build_next":
                    return TryBuildNext();
                case "build_defenses":
                    return TryBuildDefenses();
                case "trade":
                    return TryTrade();
                case "craft":
                    return TryCraftClothes();
                case "research":
                    return TryResearch();
                case "loot":
                    return TryLoot();
                case "relax":
                    return ReleaseToVanilla(); // vanilla recreation takes over when fun is low
                case "rest":
                {
                    if (pawn.CurJobDef == JobDefOf.LayDown && pawn.InBed()) return true; // already in bed: don't get her up just to lie down again
                    var bed = RestUtility.FindBedFor(pawn);
                    var j = bed != null ? JobMaker.MakeJob(JobDefOf.LayDown, bed) : JobMaker.MakeJob(JobDefOf.LayDown, pawn.Position);
                    return Order(j);
                }
                case "stay":
                {
                    var j = JobMaker.MakeJob(JobDefOf.Wait, 1500);
                    j.checkOverrideOnExpire = true;
                    return Order(j);
                }
                case "fight":
                    return DoFight(null);
                case "flee":
                {
                    var en = Enemies(pawn.Map, 90f);
                    return DoFlee(en, null);
                }
            }
            return false;
        }

        bool DoFight(string memo)
        {
            if (pawn.drafter == null) return false;
            bool real = Enemies(pawn.Map, 90f).Count > 0;
            // only runaways left: shooting them as they go is her own call
            shootRunaways = !real && Runaways(pawn.Map, WeaponRange()).Count > 0;
            if (!real && !shootRunaways) return false;
            if (shootRunaways) WriteLog("[combat] she decided to shoot the runaways as they leave");
            if (!pawn.drafter.Drafted) { pawn.drafter.Drafted = true; weDrafted = true; pawn.drafter.FireAtWill = true; }
            if (memo != null) Remember(memo);
            return true;
        }

        bool DoFlee(List<Pawn> enemies, string memo)
        {
            if (pawn.drafter != null && pawn.drafter.Drafted && weDrafted) { pawn.drafter.Drafted = false; weDrafted = false; }
            // hiding behind a door only works against animals; people open doors and corner her inside
            bool beasts = enemies.Count > 0 && enemies.All(e => e.RaceProps.Animal);
            // animals cannot open doors: if she is already inside a safe room, stay put
            if (beasts && SafeIndoors(pawn.Position, enemies))
            {
                var wait = JobMaker.MakeJob(JobDefOf.Wait);
                wait.expiryInterval = 900;
                if (memo != null) Remember("hiding indoors from angry animals");
                return Order(wait);
            }
            IntVec3 best = IntVec3.Invalid;
            float bestScore = -9999f;
            var awayDir = AwayDir(enemies);
            for (int i = 0; i < (beasts ? 160 : 80); i++)
            {
                IntVec3 c = i < 60 && TryRandomCell(pawn.Position, 40, out var near) ? near : CellFinder.RandomCell(pawn.Map);
                if (!GoodCell(c)) continue;
                // run away from them, never through or past them (a safe room is the one exception: it may be off to the side)
                bool indoorRefuge = beasts && SafeIndoors(c, enemies);
                if (!SafeRetreatCell(c, enemies, awayDir, indoorRefuge ? -0.3f : 0.3f, 6f)) continue;
                float score = enemies.Count == 0 ? 0f : enemies.Min(e => e.Position.DistanceTo(c));
                score -= c.DistanceTo(pawn.Position) * 0.15f; // prefer not too far
                if (beasts && SafeIndoors(c, enemies)) score += 60f; // behind a door beats any distance
                if (score > bestScore) { bestScore = score; best = c; }
            }
            if (beasts && best.IsValid && SafeIndoors(best, enemies)) WriteLog("[combat] angry animals -> running indoors behind a door");
            if (!best.IsValid) return false;
            var j = JobMaker.MakeJob(JobDefOf.Goto, best);
            j.locomotionUrgency = LocomotionUrgency.Sprint;
            if (memo != null) Remember(memo);
            return Order(j);
        }

        bool GoodCell(IntVec3 c)
        {
            var map = pawn.Map;
            return c.IsValid && c.InBounds(map) && c.Standable(map) && !c.Fogged(map) && pawn.CanReach(c, PathEndMode.OnCell, Danger.Some);
        }

        bool TryRandomCell(IntVec3 root, int radius, out IntVec3 result)
        {
            for (int i = 0; i < 25; i++)
            {
                var c = root + new IntVec3(Rand.RangeInclusive(-radius, radius), 0, Rand.RangeInclusive(-radius, radius));
                if (GoodCell(c)) { result = c; return true; }
            }
            result = IntVec3.Invalid;
            return false;
        }

        bool Order(Job job)
        {
            if (job == null || pawn.jobs == null) return false;
            return pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
        }

        void UpdateTalk(int now)
        {
            if (talkTarget == null) return;
            if (now > talkUntilTick || talkTarget.Dead || !talkTarget.Spawned || talkTarget.Map != pawn.Map) { ClearTalk(); return; }
            float dist = talkTarget.Position.DistanceTo(pawn.Position);
            if (dist <= 4f)
            {
                lastOwnInteractionTick = now;
                bool ok = false;
                try { ok = pawn.interactions != null && pawn.interactions.TryInteractWith(talkTarget, InteractionDefOf.Chitchat); } catch { }
                if (ok) ClearTalk();
            }
            else if (pawn.CurJobDef != JobDefOf.Goto && now % 300 == 0)
            {
                Order(JobMaker.MakeJob(JobDefOf.Goto, talkTarget.Position)); // target moved: walk again
            }
        }

        void ClearTalk() { talkTarget = null; }

        bool TryEat()
        {
            if (pawn.jobs?.curJob != null && pawn.jobs.curJob.playerForced) pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, true);
            try
            {
                var job = new JobGiver_GetFood().TryIssueJobPackage(pawn, default(JobIssueParams)).Job;
                if (job != null) return Order(job);
            }
            catch (Exception e) { Log.Warning("[AIPawn] eat failed: " + e.Message); }
            // nothing allowed to eat: un-forbid the nearest edible item and go eat it
            var food = pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree)
                .Where(t => t.Spawned && !t.Fogged() && t.def.IsNutritionGivingIngestible && pawn.RaceProps.CanEverEat(t)
                            && t.Position.DistanceTo(pawn.Position) < 70f && pawn.CanReserveAndReach(t, PathEndMode.ClosestTouch, Danger.Some))
                .OrderBy(t => t.Position.DistanceTo(pawn.Position)).FirstOrDefault();
            if (food != null)
            {
                Allow(food);
                var ij = JobMaker.MakeJob(JobDefOf.Ingest, food);
                ij.count = 1;
                return Order(ij);
            }
            return true; // no food found: vanilla AI keeps looking / works
        }

        // ---------- survival autopilot: the model's choice is overridden when life is at stake ----------
        string SurvivalOverride(string action)
        {
            if (action == "fight" || action == "flee") return action;
            var sick = SickOverride(action); // sick, freezing or overheating: bed and treatment first
            if (sick != null) return sick;
            // an elephant or a pack is out there: never send her outside on an errand
            var threats = Enemies(pawn.Map, 90f);
            if (threats.Count > 0 && DeadlyBeasts(threats) && !CanFightBeasts(threats))
            {
                if (action == "stay" || action == "rest" || action == "find_shelter" || action == "relax" || action == "eat" || action == "tend_self") return action;
                WriteLog("[combat] dangerous animals around: staying inside instead of " + action);
                return SafeIndoors(pawn.Position, threats) ? "stay" : "flee";
            }
            if (threats.Count > 0) return action; // a fight is on: no errands like trading; the combat guard decides fight or flee
            float food = pawn.needs?.food?.CurLevelPercentage ?? 1f;
            float rest = pawn.needs?.rest?.CurLevelPercentage ?? 1f;
            bool idle = action == "wander" || action == "stay" || action == "explore" || action == "chat" || action == "follow" || action == "go_to"
                        || (action == "eat" && food > 0.35f) || (action == "rest" && rest > 0.7f)
                        || ((action == "hunt" || action == "gather_food") && EnoughFood()); // more food now would only rot // eating/resting when not needed = wasted turn
            bool needsTend = false;
            try { needsTend = pawn.health?.HasHediffsNeedingTend(false) ?? false; } catch { }
            if (needsTend && HealthPct() < 0.7f && action != "tend_self" && action != "rest") return "tend_self";
            if (food < 0.25f && action != "eat" && action != "cook" && action != "hunt" && action != "gather_food") return "eat";
            if (rest < 0.15f && action != "rest") return "rest";
            var bySchedule = ScheduleOverride(action, idle, rest); // the player's Schedule tab
            if (bySchedule != null) return bySchedule;
            if (!idle) return action;
            if (PlayerRequestFresh()) return action; // the player just asked for something: don't turn her "idle" choice into chores
            if (needsTend) return "tend_self";
            if (food < 0.3f) return "eat";
            if (rest < 0.3f) return "rest";
            // very bored for too long turns into a bad mood and then a breakdown: free time goes to fun first
            // ...but not when she's on her way to her lover lying on the ground
            var loverDown = Partner();
            bool goingToLover = loverDown != null && loverDown.Downed && !loverDown.InBed() && (action == "go_to" || action == "chat" || action == "follow" || action == "tend_self");
            if ((pawn.needs?.joy?.CurLevelPercentage ?? 1f) < 0.25f && !RecentlyFailed("relax") && !goingToLover) return "relax";
            // talking to a real person (target already checked) is fine when her basic needs are OK
            if (action == "chat" || action == "follow" || action == "go_to") return action;
            if (pawn.equipment?.Primary == null && Enemies(pawn.Map, 999f).Count == 0 && !RecentlyFailed("equip_weapon")) return "equip_weapon";
            // a trader is here and she has loot to sell or silver to spend: traders leave soon, so this comes early
            if (!RecentlyFailed("trade") && (SellableCount() > 1 || SilverOwned() >= 60 || RawUnits(true) > 150) && FindTrader() != null) return "trade";
            if (pawn.ownership?.OwnedBed == null && !hutPlaced && !RecentlyFailed("find_shelter")) return "find_shelter";
            if (pawn.ownership?.OwnedBed == null && !hutPlaced && !RecentlyFailed("build_hut")) return "build_hut";
            if ((pawn.apparel?.WornApparelCount ?? 0) < 3 && !RecentlyFailed("wear_clothes") && FindApparel() != null) return "wear_clothes";
            if (!RecentlyFailed("craft") && ClothesNeeded() && FindApparel() == null) return "craft";
            if (!campfirePlaced && !AnyCookingSpot() && !RecentlyFailed("build_campfire")) return "build_campfire";
            if ((AnimalCarcasses().Count > 0 || RawFoodUnits() >= 10) && MealsReady() < 6 && AnyCookingSpot() && !RecentlyFailed("cook")) return "cook";
            if (!RecentlyFailed("mine") && OreWanted() != null) return "mine"; // short of steel or components and she has seen the ore
            if (!storagePlaced && !RecentlyFailed("make_storage")) return "make_storage";
            if (!growZonePlaced && !RecentlyFailed("grow_food")) return "grow_food";
            if (hutPlaced && (!lampPlaced || !defensesPlaced || ExpansionPending()) && !RecentlyFailed("build_next")) return "build_next";
            return action == "explore" ? action : "work"; // keep a little exploring, otherwise be useful
        }

        bool ReleaseToVanilla()
        {
            if (pawn.jobs?.curJob != null && pawn.jobs.curJob.playerForced) pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, true);
            return true;
        }

        void EnableWork(params string[] workTypes)
        {
            if (pawn.workSettings == null) return;
            try
            {
                if (!pawn.workSettings.EverWork) pawn.workSettings.EnableAndInitialize();
                foreach (var n in workTypes)
                {
                    var w = DefDatabase<WorkTypeDef>.GetNamedSilentFail(n);
                    if (w == null || pawn.WorkTypeIsDisabled(w)) continue;
                    int cur = pawn.workSettings.GetPriority(w);
                    if (cur == 0 || cur > 1) pawn.workSettings.SetPriority(w, 1);
                }
            }
            catch (Exception e) { Log.Warning("[AIPawn] enable work failed: " + e.Message); }
        }

        // she eats only when really hungry (below ~35%), so the words match that
        static string HungerWord(float f) =>
            f > 0.75f ? "full" : f > 0.35f ? "not hungry (do not eat yet)" : f > 0.15f ? "hungry" : "starving";

        static string Level(float f, string full, string ok, string low, string veryLow) =>
            f > 0.75f ? full : f > 0.45f ? ok : f > 0.2f ? low : veryLow;

        // rocket/grenade launchers: one slow shot and the blast can hit her too, so a bad everyday weapon for a solo pawn
        static bool IsLauncher(ThingDef d)
        {
            string n = (d.defName + " " + d.label).ToLowerInvariant();
            if (n.Contains("launcher") || n.Contains("piat") || n.Contains("bazooka") || n.Contains("panzer") || n.Contains("rpg") || n.Contains("rocket") || n.Contains("grenade") || n.Contains("mortar")) return true;
            try { var p = d.Verbs?.FirstOrDefault()?.defaultProjectile?.projectile; if (p != null && p.explosionRadius > 0.5f) return true; } catch { }
            return false;
        }

        bool TryEquipWeapon(float maxDist = 9999f)
        {
            var best = BestWeaponAround(maxDist);
            if (best == null) return false;
            Allow(best);
            return Order(JobMaker.MakeJob(JobDefOf.Equip, best));
        }

        // the weapon she would switch to (clearly better than what she holds, reachable), or null
        Thing BestWeaponAround(float maxDist)
        {
            var map = pawn.Map;
            // score: real guns count 3x more than melee, launchers count very little; a long walk only lowers the score a little
            float Score(Thing w, float dist) => w.MarketValue * (IsLauncher(w.def) ? 0.2f : w.def.IsRangedWeapon ? 3f : 1f) / (1f + dist / 200f);
            // Combat Extended: a gun with no ammo anywhere is useless, one with only a few rounds is worth much less
            float AmmoFactor(Thing w) { int r = RoundsFor(w); return r < 0 ? 1f : r == 0 ? 0f : r < 30 ? 0.3f : 1f; }
            var cur = pawn.equipment?.Primary;
            float bestValue = cur != null ? Score(cur, 0f) * 1.1f * AmmoFactor(cur) : 0f; // only switch for something clearly better
            Thing best = null;
            foreach (var t in map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon))
            {
                if (t == null || !t.Spawned || !t.def.IsWeapon || t.Fogged()) continue;
                float dist = t.Position.DistanceTo(pawn.Position);
                if (dist > maxDist) continue;
                float v = Score(t, dist);
                if (v <= bestValue) continue;
                v *= AmmoFactor(t);
                if (v <= bestValue) continue;
                if (!EquipmentUtility.CanEquip(t, pawn) || !pawn.CanReserveAndReach(t, PathEndMode.ClosestTouch, Danger.Some)) continue;
                best = t; bestValue = v;
            }
            return best;
        }

        // Combat Extended (read through reflection, no CE reference): does this gun use ammo, which kinds, how many rounds are loaded.
        // False for melee weapons, vanilla guns, or CE with its ammo system switched off.
        bool GunAmmo(Thing w, out List<ThingDef> ammo, out int loaded)
        {
            ammo = new List<ThingDef>(); loaded = 0;
            if (!(w is ThingWithComps gun)) return false;
            try
            {
                foreach (var comp in gun.AllComps)
                {
                    var tp = comp.GetType();
                    if (tp.Name != "CompAmmoUser") continue;
                    if (tp.GetProperty("UseAmmo")?.GetValue(comp) is bool use && !use) return false;
                    var props = comp.props;
                    var set = props?.GetType().GetField("ammoSet")?.GetValue(props);
                    var types = set?.GetType().GetField("ammoTypes")?.GetValue(set) as System.Collections.IEnumerable;
                    if (types == null) return false;
                    foreach (var link in types)
                        if (link?.GetType().GetField("ammo")?.GetValue(link) is ThingDef a) ammo.Add(a);
                    if (tp.GetProperty("CurMagCount")?.GetValue(comp) is int m) loaded = m;
                    return ammo.Count > 0;
                }
            }
            catch { }
            return false;
        }

        // rounds she could fire with this gun: loaded + carried + lying around (not forbidden). -1 = needs no ammo.
        int RoundsFor(Thing w)
        {
            if (!GunAmmo(w, out var ammo, out int loaded)) return -1;
            return loaded + ammo.Sum(a => CountOnMap(a));
        }

        bool TryFindShelter()
        {
            var bed = RestUtility.FindBedFor(pawn);
            if (bed != null)
            {
                try { pawn.ownership?.ClaimBedIfNonMedical(bed); homeSpot = bed.Position; } catch { }
                return Order(JobMaker.MakeJob(JobDefOf.Goto, bed.Position));
            }
            // no bed anywhere: a roof is only a stop-gap, so plan her own hut first (she builds it during "work")
            if (!hutPlaced && TryBuildHut()) return true;
            // hut already planned or no room to build: walk to the nearest roofed, safe spot for now
            var map = pawn.Map;
            IntVec3 best = IntVec3.Invalid; float bestD = 9999f;
            for (int i = 0; i < 300; i++)
            {
                var c = pawn.Position + new IntVec3(Rand.RangeInclusive(-50, 50), 0, Rand.RangeInclusive(-50, 50));
                if (!GoodCell(c) || !c.Roofed(map)) continue;
                float d = c.DistanceTo(pawn.Position);
                if (d < bestD) { bestD = d; best = c; }
            }
            if (best.IsValid) return Order(JobMaker.MakeJob(JobDefOf.Goto, best));
            return hutPlaced ? ReleaseToVanilla() : TryBuildHut(); // nowhere to live: build one
        }

        bool CanPlace(BuildableDef def, IntVec3 c, Rot4 rot, ThingDef stuff)
        {
            if (PlayerRefused(def)) return false; // the player cancelled this kind of plan lately
            if (def is ThingDef td && BlocksDoor(td, c, rot)) return false; // never in front of or beside a door
            try { return GenConstruct.CanPlaceBlueprintAt(def, c, rot, pawn.Map, false, null, null, stuff).Accepted; }
            catch { return false; }
        }

        void Place(BuildableDef def, IntVec3 c, Rot4 rot, ThingDef stuff)
        {
            // spots (butcher spot, crafting spot...) need no work and no materials: like the player's own placing,
            // they appear at once. A blueprint of one can sit there with nobody ever building it.
            if (BuildsInstantly(def, stuff))
            {
                PutDownNow((ThingDef)def, c, rot, stuff);
                NotePlanned(def, c, true);
                return;
            }
            GenConstruct.PlaceBlueprintForBuild(def, c, pawn.Map, rot, pawn.Faction, stuff);
            NotePlanned(def, c);
        }

        bool TryBuildHut()
        {
            if (hutPlaced) { EnableWork("Construction", "Hauling", "PlantCutting"); return ReleaseToVanilla(); }
            var map = pawn.Map;
            var wood = ThingDefOf.WoodLog;
            for (int tries = 0; tries < 80; tries++)
            {
                var o = pawn.Position + new IntVec3(Rand.RangeInclusive(-20, 20), 0, Rand.RangeInclusive(-20, 20));
                bool ok = true;
                for (int x = 0; x < 5 && ok; x++)
                    for (int z = 0; z < 5 && ok; z++)
                    {
                        var c = o + new IntVec3(x, 0, z);
                        if (!c.InBounds(map) || !c.Standable(map) || c.Fogged(map) || c.GetEdifice(map) != null) ok = false;
                        else if ((x == 0 || x == 4 || z == 0 || z == 4) && !(x == 2 && z == 0) && !CanPlace(ThingDefOf.Wall, c, Rot4.North, wood)) ok = false;
                    }
                if (!ok) continue;
                var door = o + new IntVec3(2, 0, 0);
                var bedCell = o + new IntVec3(2, 0, 2);
                if (!CanPlace(ThingDefOf.Door, door, Rot4.North, wood) || !CanPlace(ThingDefOf.Bed, bedCell, Rot4.North, wood)) continue;
                if (!pawn.CanReach(door, PathEndMode.Touch, Danger.Some)) continue;
                try
                {
                    for (int x = 0; x < 5; x++)
                        for (int z = 0; z < 5; z++)
                            if ((x == 0 || x == 4 || z == 0 || z == 4) && !(x == 2 && z == 0)) Place(ThingDefOf.Wall, o + new IntVec3(x, 0, z), Rot4.North, wood);
                    Place(ThingDefOf.Door, door, Rot4.North, wood);
                    Place(ThingDefOf.Bed, bedCell, Rot4.North, wood);
                }
                catch (Exception e) { Log.Warning("[AIPawn] build_hut failed: " + e.Message); return false; }
                hutPlaced = true;
                hutOrigin = o;
                homeSpot = bedCell;
                Remember("planned my own hut");
                TryChopWood(10);
                EnableWork("Construction", "Hauling", "PlantCutting");
                return ReleaseToVanilla();
            }
            return false;
        }

        // ---------- base building, one step at a time ----------
        bool TryBuildNext()
        {
            if (!hutPlaced) return TryBuildHut();
            if (!campfirePlaced && !AnyCookingSpot()) return TryBuildCampfire();
            if (!lampPlaced && TryPlaceLamp()) return true;
            if (!defensesPlaced && TryBuildDefenses()) return true;
            if (TryFurnish()) return true; // table + seat, end table + dresser by the bed, a shelf
            if (TryExpandBase()) return true; // generator, freezer, storeroom, traps, turret
            // everything is planned: keep building what's left (vanilla construction), get wood if short
            if (pawn.Map.listerThings.ThingsOfDef(ThingDefOf.WoodLog).Sum(t => t.stackCount) < 60) TryChopWood(6);
            EnableWork("Construction", "Hauling", "PlantCutting");
            return ReleaseToVanilla();
        }

        static ThingDef StuffFor(ThingDef def)
        {
            if (def == null || !def.MadeFromStuff) return null;
            try
            {
                var allowed = GenStuff.AllowedStuffsFor(def).ToList();
                if (allowed.Contains(ThingDefOf.WoodLog)) return ThingDefOf.WoodLog;   // wood is what she can get herself
                return GenStuff.DefaultStuffFor(def) ?? allowed.FirstOrDefault();
            }
            catch { return ThingDefOf.WoodLog; }
        }

        bool TryPlaceLamp()
        {
            if (lampPlaced) return false;
            if (!hutOrigin.IsValid) { lampPlaced = true; return false; } // home is not a hut she planned: skip
            var lamp = DefDatabase<ThingDef>.GetNamedSilentFail("TorchLamp");
            if (lamp == null) { lampPlaced = true; return false; }
            // inside corners of the 3x3 interior that the bed does not use
            foreach (var off in new[] { new IntVec3(1, 0, 1), new IntVec3(3, 0, 1), new IntVec3(1, 0, 3), new IntVec3(3, 0, 3) })
            {
                var c = hutOrigin + off;
                if (!CanPlace(lamp, c, Rot4.North, StuffFor(lamp))) continue;
                try { Place(lamp, c, Rot4.North, StuffFor(lamp)); } catch (Exception e) { Log.Warning("[AIPawn] lamp failed: " + e.Message); return false; }
                lampPlaced = true;
                Remember("planned a torch in my hut");
                EnableWork("Construction", "Hauling");
                return ReleaseToVanilla();
            }
            lampPlaced = true; // no spot: don't keep trying
            return false;
        }

        // a short sandbag/barricade line 3 cells in front of the door, with a gap in the middle to walk through.
        // the combat system then finds this cover by itself when raiders come.
        bool TryBuildDefenses()
        {
            if (defensesPlaced) return false;
            var map = pawn.Map;
            var def = DefDatabase<ThingDef>.GetNamedSilentFail("Sandbags") ?? DefDatabase<ThingDef>.GetNamedSilentFail("Barricade");
            if (def == null) { defensesPlaced = true; return false; }
            var stuff = StuffFor(def);
            IntVec3 front;
            if (hutOrigin.IsValid) front = hutOrigin + new IntVec3(0, 0, -3);
            else if (homeSpot.IsValid) front = homeSpot + new IntVec3(-2, 0, -4);
            else return false;
            int placed = 0;
            foreach (int x in new[] { 0, 1, 3, 4 })
            {
                var c = front + new IntVec3(x, 0, 0);
                if (!c.InBounds(map) || !CanPlace(def, c, Rot4.North, stuff)) continue;
                try { Place(def, c, Rot4.North, stuff); placed++; } catch { }
            }
            defensesPlaced = true;
            if (placed == 0) return false;
            Remember("planned " + placed + " " + def.label + " in front of my hut");
            WriteLog("[build] " + placed + "x " + def.label + (stuff != null ? " (" + stuff.label + ")" : "") + " in front of the hut");
            EnableWork("Construction", "Hauling");
            return ReleaseToVanilla();
        }

        bool TryBuildCampfire()
        {
            if (campfirePlaced) return TryCook();
            var map = pawn.Map;
            for (int i = 0; i < 60; i++)
            {
                var c = pawn.Position + new IntVec3(Rand.RangeInclusive(-8, 8), 0, Rand.RangeInclusive(-8, 8));
                if (!GoodCell(c) || c.GetEdifice(map) != null || !CanPlace(ThingDefOf.Campfire, c, Rot4.North, null)) continue;
                try { Place(ThingDefOf.Campfire, c, Rot4.North, null); }
                catch (Exception e) { Log.Warning("[AIPawn] build_campfire failed: " + e.Message); return false; }
                campfirePlaced = true;
                Remember("planned a campfire");
                TryChopWood(4);
                EnableWork("Construction", "Hauling", "PlantCutting", "Cooking");
                return ReleaseToVanilla();
            }
            return false;
        }

        bool TryCook()
        {
            lastKitchenTick = -999999;
            KitchenChain(Find.TickManager.TicksGame); // butcher carcasses first, then cook
            var recipe = DefDatabase<RecipeDef>.GetNamedSilentFail("CookMealSimple");
            bool any = false;
            foreach (var b in MyBuildings())
            {
                if (!(b is IBillGiver giver) || recipe == null) continue;
                if (b.def.AllRecipes == null || !b.def.AllRecipes.Contains(recipe)) continue;
                any = true;
                if (giver.BillStack.Bills.Any(x => x.recipe == recipe)) continue;
                try
                {
                    var bill = recipe.MakeNewBill();
                    if (bill is Bill_Production bp) { bp.repeatMode = BillRepeatModeDefOf.TargetCount; bp.targetCount = 6; }
                    giver.BillStack.AddBill(bill);
                }
                catch (Exception e) { Log.Warning("[AIPawn] cook bill failed: " + e.Message); }
            }
            if (!any) return campfirePlaced ? ReleaseToVanilla() : TryBuildCampfire();
            EnableWork("Cooking", "Hauling");
            return ReleaseToVanilla();
        }

        // safe prey only: animals that do NOT fight back when shot, are not predators, and are not huge/strong
        // (keeps her away from boars, thrumbos, elephants, megafauna, alpha animals, insects...)
        bool IsSafePrey(Pawn p)
        {
            try
            {
                var r = p.RaceProps;
                if (!r.Animal || p.Faction != null || p.Dead || p.Downed || p.HostileTo(pawn) || p.Fogged()) return false;
                if (r.predator) return false;
                if (r.manhunterOnDamageChance > 0.05f) return false;   // revenge chance when hurt
                if (p.kindDef.combatPower > 60f) return false;           // strong animals (vanilla boar ~ 55-80, thrumbo 500)
                if (p.BodySize > 1.6f) return false;                     // big = hard to kill, hits hard
                if (r.Insect || r.IsMechanoid) return false;
                if (r.herdAnimal && p.Map.mapPawns.AllPawnsSpawned.Count(o => o.def == p.def && !o.Dead && o.Position.DistanceTo(p.Position) < 15f) > 4) return false; // big herds stampede
                return true;
            }
            catch { return false; }
        }

        bool TryHunt()
        {
            var map = pawn.Map;
            // hunting needs a gun: walking up to an animal with a stick is how people get their heads bitten off
            if (pawn.equipment?.Primary == null || !pawn.equipment.Primary.def.IsRangedWeapon) return false;
            var prey = map.mapPawns.AllPawnsSpawned
                .Where(p => p.Position.DistanceTo(pawn.Position) < 80f && IsSafePrey(p) && map.designationManager.DesignationOn(p, DesignationDefOf.Hunt) == null)
                // most meat for the walk: body size first, distance second
                .OrderByDescending(p => p.BodySize / (1f + p.Position.DistanceTo(pawn.Position) / 40f))
                .FirstOrDefault();
            if (prey == null) return false;
            map.designationManager.AddDesignation(new Designation(prey, DesignationDefOf.Hunt));
            WriteLog("[hunt] target: " + prey.LabelShort + " (safe prey)");
            EnableWork("Hunting", "Hauling", "Cooking");
            return ReleaseToVanilla();
        }

        bool TryGather()
        {
            var map = pawn.Map;
            int n = 0;
            foreach (var t in map.listerThings.ThingsInGroup(ThingRequestGroup.HarvestablePlant).OrderBy(t => t.Position.DistanceTo(pawn.Position)))
            {
                if (n >= 12 || t.Position.DistanceTo(pawn.Position) > 60f) break;
                if (!(t is Plant p) || !p.HarvestableNow || p.def.plant.IsTree) continue;
                if (p.def.plant.harvestedThingDef == null || !p.def.plant.harvestedThingDef.IsNutritionGivingIngestible) continue;
                if (map.designationManager.DesignationOn(p) != null || p.IsForbidden(pawn)) continue;
                map.designationManager.AddDesignation(new Designation(p, DesignationDefOf.HarvestPlant));
                n++;
            }
            EnableWork("Growing", "PlantCutting", "Hauling");
            if (n == 0) return false;
            return ReleaseToVanilla();
        }

        bool TryChopWood(int count)
        {
            var map = pawn.Map;
            int n = 0;
            foreach (var t in map.listerThings.ThingsInGroup(ThingRequestGroup.HarvestablePlant).OrderBy(t => t.Position.DistanceTo(pawn.Position)))
            {
                if (n >= count || t.Position.DistanceTo(pawn.Position) > 60f) break;
                if (!(t is Plant p) || !p.def.plant.IsTree || p.Fogged()) continue;
                if (map.designationManager.DesignationOn(p) != null || p.IsForbidden(pawn)) continue;
                map.designationManager.AddDesignation(new Designation(p, DesignationDefOf.CutPlant));
                n++;
            }
            EnableWork("PlantCutting", "Hauling");
            if (n == 0) return false;
            return ReleaseToVanilla();
        }

        readonly Dictionary<string, int> failedUntil = new Dictionary<string, int>();
        bool RecentlyFailed(string action) => failedUntil.TryGetValue(action, out int t) && t > Find.TickManager.TicksGame;

        // loot: strip nearby dead strangers/enemies, then pocket the most valuable small item lying around
        bool TryLoot()
        {
            var map = pawn.Map;
            int stripped = 0;
            foreach (var t in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse))
            {
                if (stripped >= 3 || !(t is Corpse c) || !c.Spawned || c.Position.DistanceTo(pawn.Position) > 60f) continue;
                var dead = c.InnerPawn;
                if (dead == null || !dead.RaceProps.Humanlike || dead.Faction == pawn.Faction || c.Fogged()) continue;
                try
                {
                    if (!StrippableUtility.CanBeStrippedByColony(c) || map.designationManager.DesignationOn(c, DesignationDefOf.Strip) != null) continue;
                    Allow(c);
                    map.designationManager.AddDesignation(new Designation(c, DesignationDefOf.Strip));
                    stripped++;
                }
                catch { }
            }
            if (stripped > 0) EnableWork("Hauling", "BasicWorker");

            Thing best = null; float bestScore = 0f;
            foreach (var t in map.listerThings.AllThings)
            {
                if (t == null || !t.Spawned || !t.def.EverHaulable || t.def.category != ThingCategory.Item) continue;
                if (t.Position.DistanceTo(pawn.Position) > 120f || t.Fogged()) continue;
                if (t is Corpse || t.def.IsWeapon || t.def.IsApparel) continue; // weapons/clothes have their own actions
                float per = t.MarketValue;
                bool hasGun = pawn.equipment?.Primary != null && pawn.equipment.Primary.def.IsRangedWeapon;
                bool isAmmo = t.def.defName.StartsWith("Ammo_"); // Combat Extended ammo: worth grabbing once she has a gun
                if (isAmmo) per *= 2f;
                bool useful = t.def == ThingDefOf.Silver || t.def.defName == "Gold" || t.def.defName == "Jade" || t.def.IsMedicine || t.def.IsNutritionGivingIngestible && t.def.ingestible.preferability >= FoodPreferability.MealAwful
                              || t.def == ThingDefOf.ComponentIndustrial || isAmmo && hasGun;
                if (!useful) continue;
                float score = per * Math.Min(t.stackCount, 30) / (10f + t.Position.DistanceTo(pawn.Position));
                if (score > bestScore && pawn.CanReserveAndReach(t, PathEndMode.ClosestTouch, Danger.Some)) { best = t; bestScore = score; }
            }
            if (best != null)
            {
                Allow(best);
                var j = JobMaker.MakeJob(JobDefOf.TakeInventory, best);
                j.count = Math.Min(best.stackCount, best.def == ThingDefOf.Silver ? 500 : 15);
                return Order(j);
            }
            return stripped > 0 ? ReleaseToVanilla() : false;
        }

        // she takes what she needs: un-forbid the item she is about to use (no theft penalty in this game)
        static void Allow(Thing t)
        {
            try { if (t != null && t.Spawned) t.SetForbidden(false, false); } catch { }
        }

        IntVec3 HomeCenter() => homeSpot.IsValid && homeSpot.InBounds(pawn.Map) ? homeSpot : pawn.Position;

        // =====================================================================
        // Kitchen chain (runs on its own): carcass -> butcher spot -> raw meat -> campfire -> meals
        // A campfire cannot butcher; that needs a butcher spot (or butcher table).
        // =====================================================================
        int lastKitchenTick = -999999;
        const int KitchenEveryTicks = 1250; // about half an in-game hour

        List<Corpse> AnimalCarcasses()
        {
            var map = pawn.Map;
            var home = HomeCenter();
            // only carcasses the butcher job will actually take (the default job skips insects and odd creatures),
            // otherwise she would keep "waiting for a carcass" that never gets butchered
            var butcher = DefDatabase<RecipeDef>.GetNamedSilentFail("ButcherCorpseFlesh");
            var filter = butcher?.defaultIngredientFilter;
            return map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>()
                .Where(c => c.Spawned && c.InnerPawn != null && c.InnerPawn.RaceProps.Animal && c.InnerPawn.RaceProps.IsFlesh
                            && !c.InnerPawn.RaceProps.Insect
                            && c.GetRotStage() == RotStage.Fresh && !c.Position.Fogged(map) && c.Position.DistanceTo(home) < 90f
                            && (filter == null || filter.Allows(c)))
                .ToList();
        }

        int RawFoodUnits()
        {
            var map = pawn.Map;
            return map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree)
                .Where(t => t.Spawned && !(t is Corpse) && t.def.IsIngestible && t.def.ingestible != null && !t.Position.Fogged(map)
                            && (t.def.ingestible.preferability == FoodPreferability.RawBad || t.def.ingestible.preferability == FoodPreferability.RawTasty))
                .Sum(t => t.stackCount);
        }

        int MealsReady()
        {
            return pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree)
                .Where(t => t.Spawned && !(t is Corpse) && t.def.IsIngestible && t.def.ingestible != null
                            && t.def.ingestible.preferability >= FoodPreferability.MealAwful)
                .Sum(t => t.stackCount);
        }

        // adds the bill to every building that can do it; targetCount < 0 = do forever
        bool EnsureBill(string recipeName, int targetCount)
        {
            var recipe = DefDatabase<RecipeDef>.GetNamedSilentFail(recipeName);
            if (recipe == null) return false;
            bool any = false;
            foreach (var b in MyBuildings())
            {
                if (!(b is IBillGiver giver) || b.def.AllRecipes == null || !b.def.AllRecipes.Contains(recipe)) continue;
                any = true;
                if (giver.BillStack.Bills.Any(x => x.recipe == recipe)) continue;
                try
                {
                    var bill = recipe.MakeNewBill();
                    if (bill is Bill_Production bp)
                    {
                        if (targetCount < 0) bp.repeatMode = BillRepeatModeDefOf.Forever;
                        else { bp.repeatMode = BillRepeatModeDefOf.TargetCount; bp.targetCount = targetCount; }
                    }
                    giver.BillStack.AddBill(bill);
                    WriteLog("[kitchen] new job at " + b.LabelShort + ": " + recipe.label);
                }
                catch (Exception e) { Log.Warning("[AIPawn] bill " + recipeName + " failed: " + e.Message); }
            }
            return any;
        }

        // buildings that belong to her (works whether or not she is in the player faction)
        IEnumerable<Building> MyBuildings()
        {
            var map = pawn.Map;
            if (pawn.Faction == Faction.OfPlayer) return map.listerBuildings.allBuildingsColonist;
            return map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial).OfType<Building>().Where(b => b.Faction == pawn.Faction);
        }

        IntVec3 butcherCell = IntVec3.Invalid; // where she last planned a butcher spot

        // hunting orders on animals that fight back (old saves, other code, mods) are cancelled
        void CancelUnsafeHunts()
        {
            try
            {
                var dm = pawn.Map?.designationManager;
                if (dm == null) return;
                var hunts = dm.SpawnedDesignationsOfDef(DesignationDefOf.Hunt).ToList();
                if (hunts.Count == 0) return;
                bool plenty = FoodDays() > 5f && !PlayerRequestFresh(); // the player asked for something (maybe this hunt): rot is their call
                foreach (var d in hunts)
                {
                    if (!(d.target.Thing is Pawn a) || a.Dead) continue;
                    if (!IsSafePrey(a)) { dm.RemoveDesignation(d); WriteLog("[hunt] cancelled hunting " + a.LabelShort + " (too dangerous)"); }
                    else if (plenty) { dm.RemoveDesignation(d); WriteLog("[hunt] cancelled hunting " + a.LabelShort + " (enough food, it would rot)"); }
                }
            }
            catch (Exception e) { Log.Warning("[AIPawn] hunt cleanup: " + e.Message); }
        }

        // big, strong or several angry animals: never fight them, get behind a door
        // Animals: fight them from range when she can, hide only when she can't.
        // Start: a gun in hand, healthy, not a huge pack, and the fast ones still far enough off to get shots in.
        // Once she's fighting she keeps at it (turning her back on a fast animal is worse) unless she gets hurt.
        bool beastFighting;

        // How far to stay from gunmen and from biters/knife-men, by the kind of gun in her hands.
        string lastGunStyleLog = "";
        string GunStyle(float range, out float keepGuns, out float keepMelee)
        {
            var w = pawn.equipment?.Primary;
            string n = ((w?.def.defName ?? "") + " " + (w?.def.label ?? "")).ToLowerInvariant();
            var verb = w?.def.Verbs?.FirstOrDefault();
            int burst = verb?.burstShotCount ?? 1;
            var tags = w?.def.weaponTags ?? new List<string>();
            string style;
            if (n.Contains("shotgun") || n.Contains("blunderbuss") || tags.Any(t => t.ToLowerInvariant().Contains("shotgun")))
            { style = "shotgun"; keepGuns = Mathf.Clamp(range * 0.5f, 6f, 10f); keepMelee = 8f; }
            else if (n.Contains("sniper") || n.Contains("marksman") || n.Contains("dmr") || tags.Any(t => t.ToLowerInvariant().Contains("sniper")) || (range >= 60f && burst <= 1))
            { style = "sniper"; keepGuns = Mathf.Clamp(range * 0.45f, 20f, 30f); keepMelee = 20f; }
            else if (n.Contains("machine gun") || n.Contains("machinegun") || n.Contains("lmg") || n.Contains("bren") || n.Contains("minigun") || (burst >= 5 && range >= 35f))
            { style = "machine gun"; keepGuns = Mathf.Clamp(range * 0.35f, 15f, 20f); keepMelee = 16f; }
            else if (range < 30f)
            { style = "pistol/SMG"; keepGuns = 10f; keepMelee = 10f; }
            else
            { style = "rifle"; keepGuns = Mathf.Clamp(range * 0.35f, 12f, 18f); keepMelee = 14f; }
            string key = (w?.def.defName ?? "none") + style;
            if (key != lastGunStyleLog)
            {
                lastGunStyleLog = key;
                WriteLog("[combat] " + (w?.LabelShort ?? "no gun") + " = " + style + " (range " + (int)range + "): keeps " + (int)keepGuns + " cells from gunmen, " + (int)keepMelee + " from melee/animals");
            }
            return style;
        }
        bool CanFightBeasts(List<Pawn> enemies)
        {
            var beasts = enemies.Where(e => e.RaceProps.Animal && !e.Downed).ToList();
            if (beasts.Count == 0) { beastFighting = false; return false; }
            var gun = pawn.equipment?.Primary;
            bool ok = gun != null && gun.def.IsRangedWeapon && HealthPct() >= 0.55f && pawn.health.hediffSet.BleedRateTotal < 0.15f && beasts.Count <= 5;
            if (ok && !beastFighting)
            {
                float mySpeed = pawn.GetStatValue(StatDefOf.MoveSpeed);
                GunStyle(WeaponRange(), out _, out float keepMelee);
                float startGap = keepMelee + 4f; // fast animals must be at least this far off to start shooting
                foreach (var b in beasts)
                {
                    float dist = b.Position.DistanceTo(pawn.Position);
                    bool faster = b.GetStatValue(StatDefOf.MoveSpeed) >= mySpeed * 0.95f;
                    if ((faster && dist < startGap) || dist < 7f) { ok = false; break; }
                }
                if (ok) WriteLog("[combat] " + beasts.Count + " dangerous animal(s): she has a gun and room to shoot -> fighting them from range");
            }
            else if (!ok && beastFighting) WriteLog("[combat] too hurt or too many animals -> breaking off to safety");
            beastFighting = ok;
            return ok;
        }

        bool DeadlyBeasts(List<Pawn> enemies)
        {
            var beasts = enemies.Where(e => e.RaceProps.Animal).ToList();
            if (beasts.Count == 0) return false;
            if (beasts.Count >= 2) return true;
            var b = beasts[0];
            return b.RaceProps.predator || b.BodySize > 1.6f || (b.kindDef?.combatPower ?? 0f) > 60f;
        }

        // inside a closed room that no enemy is in (animals cannot open doors)
        bool SafeIndoors(IntVec3 c, List<Pawn> enemies)
        {
            var map = pawn.Map;
            var room = c.GetRoom(map);
            if (room == null || room.PsychologicallyOutdoors || room.TouchesMapEdge) return false;
            return !enemies.Any(e => e.GetRoom() == room);
        }

        bool InHutArea(IntVec3 c) => hutOrigin.IsValid && c.x >= hutOrigin.x - 1 && c.x <= hutOrigin.x + 5 && c.z >= hutOrigin.z - 4 && c.z <= hutOrigin.z + 5;

        // true when a butcher spot/table exists or is already planned
        bool EnsureButcherSpot()
        {
            var recipe = DefDatabase<RecipeDef>.GetNamedSilentFail("ButcherCorpseFlesh");
            var spot = DefDatabase<ThingDef>.GetNamedSilentFail("ButcherSpot");
            if (recipe == null || spot == null) return false;
            var map = pawn.Map;
            if (MyBuildings().Any(b => b is IBillGiver && b.def.AllRecipes != null && b.def.AllRecipes.Contains(recipe))) return true;
            bool planned = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
                .Any(t => (t.Faction == pawn.Faction || t.Faction == Faction.OfPlayer) && t.def.entityDefToBuild is ThingDef td && td.AllRecipes != null && td.AllRecipes.Contains(recipe));
            if (planned) return true;
            // the spot she planned earlier is still there (blueprint, frame or built)
            if (butcherCell.IsValid && butcherCell.InBounds(map) &&
                butcherCell.GetThingList(map).Any(t => t.def == spot || t.def.entityDefToBuild == spot)) return true;
            var fire = MyBuildings().FirstOrDefault(b => b.def == ThingDefOf.Campfire);
            var anchor = fire != null ? fire.Position : HomeCenter();
            for (int i = 0; i < 80; i++)
            {
                var c = anchor + new IntVec3(Rand.RangeInclusive(-4, 4), 0, Rand.RangeInclusive(-4, 4));
                if (c == anchor || InHutArea(c) || !GoodCell(c) || c.GetEdifice(map) != null || !CanPlace(spot, c, Rot4.North, null)) continue;
                try { Place(spot, c, Rot4.North, null); butcherCell = c; }
                catch (Exception e) { Log.Warning("[AIPawn] butcher spot failed: " + e.Message); return false; }
                Remember("set up a butcher spot by the campfire");
                WriteLog("[kitchen] " + (BuildsInstantly(spot, null) ? "put down" : "planned") + " a butcher spot near " + (fire != null ? "the campfire" : "home"));
                return true;
            }
            return false;
        }

        // ---------- food stock & spoilage ----------
        // fresh food near home, in days she can live on it (she eats about 1.6 nutrition a day)
        float FoodDays()
        {
            var map = pawn.Map; var home = HomeCenter(); float nut = 0f;
            foreach (var t in map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree))
            {
                if (t is Corpse || !t.Spawned || t.def.IsDrug || !t.def.IsNutritionGivingIngestible) continue;
                if (t.Position.DistanceTo(home) > 40f || t.IsForbidden(pawn) || t.GetRotStage() != RotStage.Fresh) continue;
                nut += t.GetStatValue(StatDefOf.Nutrition) * t.stackCount;
            }
            return nut / 1.6f;
        }

        // enough food (or a carcass still waiting): more hunting would only rot
        bool EnoughFood() => FoodDays() > 3f || AnimalCarcasses().Count > 0;

        int RawUnits(bool meat)
        {
            var home = HomeCenter();
            return pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree)
                .Where(t => t.Spawned && !(t is Corpse) && t.def.IsIngestible && t.def.ingestible != null && !t.def.IsDrug
                            && (t.def.ingestible.preferability == FoodPreferability.RawBad || t.def.ingestible.preferability == FoodPreferability.RawTasty)
                            && t.def.IsMeat == meat && t.GetRotStage() == RotStage.Fresh && t.Position.DistanceTo(home) < 40f)
                .Sum(t => t.stackCount);
        }

        void SetBillTarget(string recipeName, int target)
        {
            var recipe = DefDatabase<RecipeDef>.GetNamedSilentFail(recipeName);
            if (recipe == null) return;
            foreach (var b in MyBuildings())
                if (b is IBillGiver g)
                    foreach (var bill in g.BillStack.Bills)
                        if (bill.recipe == recipe && bill is Bill_Production bp && bp.repeatMode == BillRepeatModeDefOf.TargetCount) bp.targetCount = target;
        }

        const string DumpLabel = "Rot dump";
        bool dumpPlaced;

        // rotten food leaves the pantry and goes to a dump spot away from home
        void HandleRot()
        {
            var map = pawn.Map;
            var rotten = DefDatabase<SpecialThingFilterDef>.GetNamedSilentFail("AllowRotten");
            var fresh = DefDatabase<SpecialThingFilterDef>.GetNamedSilentFail("AllowFresh");
            if (rotten == null) return;
            foreach (var z in map.zoneManager.AllZones.OfType<Zone_Stockpile>())
                if (z.label != DumpLabel && z.Cells.Any(c => c.Roofed(map))) z.settings.filter.SetAllow(rotten, false);
            if (dumpPlaced) return;
            var home = HomeCenter();
            bool anyRot = map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree)
                .Any(t => t.Spawned && t.def.IsIngestible && t.Position.DistanceTo(home) < 40f && t.GetRotStage() != RotStage.Fresh);
            if (!anyRot) return;
            if (!FindPatch(2, 2, c => !c.Roofed(map) && c.DistanceTo(home) >= 10f, out var o, 22, true)) return;
            var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
            map.zoneManager.RegisterZone(zone);
            for (int x = 0; x < 2; x++) for (int z = 0; z < 2; z++) zone.AddCell(o + new IntVec3(x, 0, z));
            zone.label = DumpLabel;
            zone.settings.filter.SetDisallowAll();
            zone.settings.filter.SetAllow(ThingCategoryDefOf.Foods, true);
            zone.settings.filter.SetAllow(ThingCategoryDefOf.Corpses, true);
            if (fresh != null) zone.settings.filter.SetAllow(fresh, false);
            zone.settings.filter.SetAllow(rotten, true);
            zone.settings.Priority = StoragePriority.Low;
            dumpPlaced = true;
            WriteLog("[food] made a dump spot away from home for rotten food");
        }

        // ---------- research: if she has a bench, she studies when nothing else needs doing ----------
        // (Research is the last work type, so it only fills idle time.) If no project is chosen, she picks a useful one.
        static readonly string[] UsefulResearch = { "Pemmican", "Electricity", "AirConditioning", "Smithing", "ComplexClothing", "Stonecutting", "ComplexFurniture", "Batteries", "GunTurrets" };

        void ResearchIfBench()
        {
            try
            {
                if (!MyBuildings().Any(b => b is Building_ResearchBench)) return;
                EnableWork("Research");
                var rm = Find.ResearchManager;
                if (rm == null || rm.GetProject() != null) return; // the player already picked one
                ResearchProjectDef pick = null;
                foreach (var n in UsefulResearch)
                {
                    var p = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(n);
                    if (p != null && !p.IsFinished && p.CanStartNow) { pick = p; break; }
                }
                if (pick == null)
                    pick = DefDatabase<ResearchProjectDef>.AllDefs.Where(p => !p.IsFinished && p.CanStartNow && p.knowledgeCategory == null)
                        .OrderBy(p => p.baseCost).FirstOrDefault();
                if (pick == null) return;
                rm.SetCurrentProject(pick);
                WriteLog("[research] started: " + pick.label);
                Remember("started researching " + pick.label);
            }
            catch (Exception e) { Log.Warning("[AIPawn] research: " + e.Message); }
        }

        void KitchenChain(int now)
        {
            if (now - lastKitchenTick < KitchenEveryTicks) return;
            lastKitchenTick = now;
            try
            {
                if (pawn.Map == null) return;
                EnsurePantry();
                if (pantryPlaced) KeepFoodOutOfOutdoorStorage(null);
                var carcasses = AnimalCarcasses();
                int raw = RawFoodUnits();
                bool busy = false;
                if (carcasses.Count > 0)
                {
                    foreach (var c in carcasses) Allow(c);
                    if (EnsureButcherSpot()) { EnsureBill("ButcherCorpseFlesh", -1); busy = true; }
                }
                // one simple meal needs about 10 raw meat/veg. Meals keep twice as long as raw meat,
                // so with a big pile of meat she cooks more (in batches of four), and makes pemmican when she has vegetables too
                if ((raw >= 10 || carcasses.Count > 0) && EnsureBill("CookMealSimple", 8)) busy = true;
                int meat = RawUnits(true), veg = RawUnits(false);
                int mealTarget = Mathf.Clamp(8 + meat / 15, 8, 20);
                SetBillTarget("CookMealSimple", mealTarget);
                if (meat >= 60 && EnsureBill("CookMealSimpleBulk", mealTarget)) busy = true;
                SetBillTarget("CookMealSimpleBulk", mealTarget);
                if (meat >= 20 && veg >= 20 && EnsureBill("Make_Pemmican", 60)) busy = true;
                HandleRot();
                if (busy) EnableWork("Cooking", "Hauling", "Construction");
                ResearchIfBench();
                ExpansionTick();
            }
            catch (Exception e) { Log.Warning("[AIPawn] kitchen: " + e.Message); }
        }

        bool AnyCookingSpot()
        {
            var recipe = DefDatabase<RecipeDef>.GetNamedSilentFail("CookMealSimple");
            if (recipe == null) return true;
            return MyBuildings().Any(b => b is IBillGiver && b.def.AllRecipes != null && b.def.AllRecipes.Contains(recipe));
        }

        bool TryTendSelf()
        {
            try { if (pawn.playerSettings != null) pawn.playerSettings.selfTend = true; } catch { }
            EnableWork("Doctor");
            // order the tending right now: leaving it to vanilla work meant she ate, hauled or fought first and bled for minutes
            bool needs = false;
            try { needs = pawn.health.HasHediffsNeedingTend(false); } catch { }
            if (!needs || pawn.Downed || pawn.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)) return ReleaseToVanilla();
            UnforbidMedicine();
            Thing med = null;
            try { med = HealthAIUtility.FindBestMedicine(pawn, pawn); } catch { }
            var j = med != null ? JobMaker.MakeJob(JobDefOf.TendPatient, pawn, med) : JobMaker.MakeJob(JobDefOf.TendPatient, pawn);
            if (med != null) { try { j.count = Medicine.GetMedicineCountToFullyHeal(pawn); } catch { j.count = 1; } }
            if (Order(j))
            {
                WriteLog("[health] tending her own wounds now" + (med != null ? " with " + med.LabelShort : " (no medicine, bare hands)"));
                return true;
            }
            return ReleaseToVanilla(); // vanilla doctor work tends herself (selfTend on)
        }

        // medicine found lying around starts forbidden, so tending skipped it and used bare hands.
        // On her own map she may take any of it; on someone else's settlement map only what lies in her home area (no stealing).
        void UnforbidMedicine()
        {
            var map = pawn.Map;
            if (map == null) return;
            bool ownMap = map.ParentFaction == null || map.ParentFaction == pawn.Faction;
            int n = 0;
            foreach (var t in map.listerThings.ThingsInGroup(ThingRequestGroup.Medicine).ToList())
            {
                if (!t.Spawned || !t.IsForbidden(pawn) || t.Position.Fogged(map) || t.Position.DistanceTo(pawn.Position) > 70f) continue;
                if (!ownMap && !map.areaManager.Home[t.Position]) continue;
                if (!pawn.CanReach(t, PathEndMode.ClosestTouch, Danger.Some)) continue;
                Allow(t); n += t.stackCount;
            }
            if (n > 0) { WriteLog("[health] found " + n + " medicine that was forbidden: allowed it"); EnableWork("Hauling"); }
        }

        Thing FindApparel()
        {
            if (pawn.apparel == null) return null;
            Thing best = null; float bestV = 0f;
            foreach (var t in pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.Apparel))
            {
                if (!(t is Apparel a) || !a.Spawned || a.Fogged()) continue; // clothes taken from corpses are fine too
                if (a.Position.DistanceTo(pawn.Position) > 70f) continue;
                try
                {
                    if (!ApparelUtility.HasPartsToWear(pawn, a.def) || !pawn.apparel.CanWearWithoutDroppingAnything(a.def)) continue;
                    if (!EquipmentUtility.CanEquip(a, pawn) || !pawn.CanReserveAndReach(a, PathEndMode.ClosestTouch, Danger.Some)) continue;
                }
                catch { continue; }
                if (TooWarmToWear(a)) continue; // no parkas and fur hats in the heat
                float v = a.MarketValue * (a.WornByCorpse ? 0.6f : 1f); // prefer clean clothes, but corpse clothes still count
                if (v > bestV) { best = a; bestV = v; }
            }
            return best;
        }

        bool TryWearClothes()
        {
            var a = FindApparel();
            if (a != null) { Allow(a); return Order(JobMaker.MakeJob(JobDefOf.Wear, a)); }
            // nothing on the ground: strip nearby corpses so their clothes/armor drop, then wear them next turn
            return TryLoot();
        }

        // TryMine lives in Mining.cs (ore she is short of first, own land only)

        // allowPlants: trees/bushes are fine (a growing zone gets them cut), only walls, water and buildings block
        bool FindPatch(int w, int h, Func<IntVec3, bool> cellOk, out IntVec3 origin, int radius = 15, bool allowPlants = false)
        {
            var map = pawn.Map;
            var center = HomeCenter();
            for (int tries = 0; tries < 160; tries++)
            {
                var o = center + new IntVec3(Rand.RangeInclusive(-radius, radius), 0, Rand.RangeInclusive(-radius, radius));
                bool ok = true;
                for (int x = 0; x < w && ok; x++)
                    for (int z = 0; z < h && ok; z++)
                    {
                        var c = o + new IntVec3(x, 0, z);
                        if (!c.InBounds(map) || c.Fogged(map) || !(allowPlants ? c.Walkable(map) : c.Standable(map)) || c.GetEdifice(map) != null || map.zoneManager.ZoneAt(c) != null || !cellOk(c)) ok = false;
                    }
                if (ok && pawn.CanReach(o, PathEndMode.OnCell, Danger.Some)) { origin = o; return true; }
            }
            origin = IntVec3.Invalid;
            return false;
        }

        bool TryGrowFood()
        {
            if (growZonePlaced) { EnableWork("Growing", "PlantCutting"); return ReleaseToVanilla(); }
            var map = pawn.Map;
            var plant = DefDatabase<ThingDef>.GetNamedSilentFail("Plant_Potato") ?? DefDatabase<ThingDef>.GetNamedSilentFail("Plant_Rice");
            if (plant == null) return false;
            // try a 5x5 field close to home first, then look further and accept a smaller field
            IntVec3 o = IntVec3.Invalid; int w = 0, h = 0;
            foreach (var (sw, sh, r) in new[] { (5, 5, 15), (5, 5, 30), (4, 4, 30), (3, 4, 45) })
            {
                if (FindPatch(sw, sh, c => !c.Roofed(map) && map.fertilityGrid.FertilityAt(c) >= 0.7f, out o, r, true)) { w = sw; h = sh; break; }
            }
            if (w == 0) { WriteLog("[farm] no open fertile ground near home for a field"); return false; }
            try
            {
                var zone = new Zone_Growing(map.zoneManager);
                map.zoneManager.RegisterZone(zone);
                for (int x = 0; x < w; x++) for (int z = 0; z < h; z++) zone.AddCell(o + new IntVec3(x, 0, z));
                WriteLog("[farm] planted a " + w + "x" + h + " " + plant.label + " field");
                zone.SetPlantDefToGrow(plant);
            }
            catch (Exception e) { Log.Warning("[AIPawn] grow_food failed: " + e.Message); return false; }
            growZonePlaced = true;
            Remember("planted a food field");
            EnableWork("Growing", "PlantCutting");
            return ReleaseToVanilla();
        }

        bool TryMakeStorage()
        {
            if (storagePlaced) { EnableWork("Hauling"); return ReleaseToVanilla(); }
            var map = pawn.Map;
            if (!FindPatch(4, 4, c => true, out var o)) return false;
            try
            {
                var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
                map.zoneManager.RegisterZone(zone);
                for (int x = 0; x < 4; x++) for (int z = 0; z < 4; z++) zone.AddCell(o + new IntVec3(x, 0, z));
                // outdoor storage is for wood, stone, steel, gear: food and medicine go inside the home
                if (!zone.Cells.Any(c => c.Roofed(map)))
                {
                    zone.settings.filter.SetAllow(ThingCategoryDefOf.Foods, false);
                    zone.settings.filter.SetAllow(ThingCategoryDefOf.Medicine, false);
                }
            }
            catch (Exception e) { Log.Warning("[AIPawn] make_storage failed: " + e.Message); return false; }
            storagePlaced = true;
            Remember("made a storage area");
            EnableWork("Hauling");
            return ReleaseToVanilla();
        }

        // ---------- pantry: food & medicine are kept INSIDE her home, never outside in the rain ----------
        bool pantryPlaced;

        void KeepFoodOutOfOutdoorStorage(Zone_Stockpile except)
        {
            var map = pawn.Map;
            foreach (var z in map.zoneManager.AllZones.OfType<Zone_Stockpile>().ToList())
            {
                if (z == except || z.label == DumpLabel || z.Cells.Any(c => c.Roofed(map))) continue; // only fully open-air stockpiles
                try
                {
                    z.settings.filter.SetAllow(ThingCategoryDefOf.Foods, false);
                    z.settings.filter.SetAllow(ThingCategoryDefOf.Medicine, false);
                }
                catch { }
            }
        }

        void EnsurePantry()
        {
            if (pantryPlaced) return;
            var map = pawn.Map;
            // a kitchen or workshop first, the bedroom only if it is the one room she has (only real, finished, roofed rooms count)
            var room = PantryRoom(2, out var free);
            if (room == null) return;
            var cells = free.Take(6).ToList();
            try
            {
                var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
                map.zoneManager.RegisterZone(zone);
                foreach (var c in cells) zone.AddCell(c);
                zone.settings.filter.SetDisallowAll();
                zone.settings.filter.SetAllow(ThingCategoryDefOf.Foods, true);
                zone.settings.filter.SetAllow(ThingCategoryDefOf.Medicine, true);
                zone.settings.filter.SetAllow(ThingDefOf.Silver, true);
                zone.settings.Priority = StoragePriority.Important;
                pantryPlaced = true;
                KeepFoodOutOfOutdoorStorage(zone);
                Remember("made a pantry inside my home for food and medicine");
                WriteLog("[storage] pantry in the " + (room.Role?.label ?? "home") + " (" + cells.Count + " cells): food, medicine, silver");
                EnableWork("Hauling");
            }
            catch (Exception e) { Log.Warning("[AIPawn] pantry failed: " + e.Message); }
        }

        // =====================================================================
        // Money & trading: sell spare loot to traders, buy what she needs (no trade window needed)
        // =====================================================================
        Pawn pendingTrader;
        int pendingTradeUntil;
        int lastTraderSeenId = -1;

        Pawn FindTrader(bool needReach = true)
        {
            var map = pawn.Map;
            if (map == null) return null;
            return map.mapPawns.AllPawnsSpawned
                .Where(p => p != pawn && p.trader != null && p.CanTradeNow && !p.Dead && !p.Downed && !p.HostileTo(pawn)
                            && (!needReach || pawn.CanReach(p, PathEndMode.Touch, Danger.Some)))
                .OrderBy(p => p.Position.DistanceTo(pawn.Position))
                .FirstOrDefault();
        }

        // what she happily sells: spare guns, clothes, leather, drugs, gold/jade. Never food, medicine, silver or ammo.
        static bool ShouldSell(Thing t)
        {
            var d = t?.def;
            if (d == null || t is Corpse || d.category != ThingCategory.Item || OnKeepList(d)) return false;
            if (d == ThingDefOf.Silver || d.IsMedicine || d.defName.StartsWith("Ammo_")) return false;
            if (d.IsDrug) return true;
            if (d.IsIngestible) return false;
            try { if (d.IsLeather) return true; } catch { }
            if (d.defName == "Gold" || d.defName == "Jade") return true;
            // building materials (wood, steel, cloth, stone blocks...) are for her own building, never sold.
            // In this mod list wood even counts as a primary weapon, so this check must come before IsWeapon.
            if (d.IsStuff || d == ThingDefOf.ComponentIndustrial) return false;
            if (d.IsWeapon) return d.equipmentType == EquipmentType.Primary;
            return d.IsApparel;
        }

        bool Owned(Thing t)
        {
            var map = pawn.Map;
            return t.Spawned && !t.Position.Fogged(map) && (t.IsInAnyStorage() || map.areaManager.Home[t.Position]);
        }

        int CountOwned(Func<ThingDef, bool> pick)
        {
            int n = 0;
            foreach (var t in pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver))
                if (pick(t.def) && Owned(t)) n += t.stackCount;
            if (pawn.inventory?.innerContainer != null)
                foreach (var t in pawn.inventory.innerContainer) if (pick(t.def)) n += t.stackCount;
            return n;
        }

        int SilverOwned() => CountOwned(d => d == ThingDefOf.Silver);

        int SellableCount() =>
            pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).Count(t => ShouldSell(t) && Owned(t))
            + (pawn.inventory?.innerContainer?.Count(t => t.def.equipmentType != EquipmentType.Primary && ShouldSell(t)) ?? 0);

        // un-forbid spare gear lying near home so it gets hauled into storage, ready to sell
        void MarkLootForSale()
        {
            try
            {
                var map = pawn.Map;
                var home = HomeCenter();
                int n = 0;
                foreach (var t in map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver))
                {
                    if (n >= 40) break;
                    if (!ShouldSell(t) || !t.Spawned || t.Position.Fogged(map) || t.IsInAnyStorage()) continue;
                    if (t.Position.DistanceTo(home) > 50f || !t.IsForbidden(pawn)) continue;
                    Allow(t); n++;
                }
                if (n > 0) { EnableWork("Hauling"); if (AIPawnMod.Settings.debugLog) WriteLog("[money] marked " + n + " spare items to haul and sell"); }
            }
            catch (Exception e) { Log.Warning("[AIPawn] loot-for-sale: " + e.Message); }
        }

        // Combat Extended: which ammo her gun takes (read through reflection, no CE reference needed)
        List<ThingDef> AmmoForGun() => GunAmmo(pawn.equipment?.Primary, out var ammo, out _) ? ammo : new List<ThingDef>();

        bool TryTrade()
        {
            var trader = FindTrader();
            if (trader == null) return false;
            if (RecentlyFailed("trade")) { WriteLog("[trade] already checked " + trader.LabelShort + ": nothing new to trade yet"); return false; }
            if (pawn.Position.DistanceTo(trader.Position) <= 3f) return DoTrade(trader);
            pendingTrader = trader;
            pendingTradeUntil = Find.TickManager.TicksGame + TicksPerHour * 2;
            Remember("went to trade with " + trader.LabelShort);
            return Order(JobMaker.MakeJob(JobDefOf.Goto, trader.Position));
        }

        void TradeTick(int now)
        {
            var t = pendingTrader;
            if (t == null) return;
            if (now > pendingTradeUntil || !t.Spawned || t.Map != pawn.Map || !t.CanTradeNow || dangerActive) { pendingTrader = null; return; }
            if (pawn.Position.DistanceTo(t.Position) <= 3f) { pendingTrader = null; DoTrade(t); return; }
            // still walking there? follow the trader (caravans wander); if she switched to something else, give up
            if (pawn.CurJobDef == JobDefOf.Goto) Order(JobMaker.MakeJob(JobDefOf.Goto, t.Position));
            else pendingTrader = null;
        }

        void DropTradeGoodsFromInventory()
        {
            var inv = pawn.inventory?.innerContainer;
            if (inv == null) return;
            var map = pawn.Map;
            foreach (var t in inv.ToList())
            {
                if (t.def.IsWeapon && t.def.equipmentType == EquipmentType.Primary) continue; // sidearms stay with her
                if (t.def != ThingDefOf.Silver && !ShouldSell(t)) continue;
                if (inv.TryDrop(t, pawn.Position, map, ThingPlaceMode.Near, out var dropped) && dropped != null)
                {
                    Allow(dropped);
                    try { map.areaManager.Home[dropped.Position] = true; } catch { } // traders only deal in things at home or in storage
                }
            }
        }

        static int TradeSign(Tradeable t, TradeAction want)
        {
            foreach (int s in new[] { 1, -1 })
            {
                if (!t.CanAdjustTo(s).Accepted) continue;
                t.AdjustTo(s);
                bool ok = t.ActionToDo == want;
                t.AdjustTo(0);
                if (ok) return s;
            }
            return 0;
        }

        static int SilverAfterDeal(TradeDeal deal)
        {
            deal.UpdateCurrencyCount();
            return deal.CurrencyTradeable?.CountPostDealFor(Transactor.Colony) ?? 0;
        }

        static void Buy(TradeDeal deal, Func<ThingDef, bool> pick, int wantUnits, int keepSilver, List<string> log, Func<Tradeable, float> preferHigh = null)
        {
            if (wantUnits <= 0) return;
            var offers = deal.AllTradeables.Where(t => !t.IsCurrency && t.ThingDef != null && pick(t.ThingDef) && t.CountHeldBy(Transactor.Trader) > 0);
            offers = preferHigh != null ? offers.OrderByDescending(preferHigh) : offers.OrderBy(t => t.GetPriceFor(TradeAction.PlayerBuys));
            int left = wantUnits;
            foreach (var t in offers.ToList())
            {
                if (left <= 0) break;
                int sign = TradeSign(t, TradeAction.PlayerBuys);
                if (sign == 0) continue;
                int max = Math.Min(left, t.CountHeldBy(Transactor.Trader));
                int step = Math.Max(1, max / 25), n = 0;
                while (n < max)
                {
                    int next = Math.Min(max, n + step);
                    if (!t.CanAdjustTo(sign * next).Accepted) break;
                    t.AdjustTo(sign * next);
                    if (SilverAfterDeal(deal) < keepSilver) { t.AdjustTo(sign * n); SilverAfterDeal(deal); break; }
                    n = next;
                }
                if (n > 0) { log.Add(n + "x " + t.Label); left -= n; }
            }
        }

        bool DoTrade(Pawn trader)
        {
            DropTradeGoodsFromInventory();
            var sold = new List<string>();
            var bought = new List<string>();
            bool done = false;
            try
            {
                TradeSession.SetupWith(trader, pawn, false);
                var deal = TradeSession.deal;
                if (deal == null) return false;

                // sell: spare loot, but keep her best spare gun in case hers breaks
                var spare = deal.AllTradeables
                    .Where(t => !t.IsCurrency && t.ThingDef != null && t.ThingDef.IsRangedWeapon && !IsLauncher(t.ThingDef) && t.CountHeldBy(Transactor.Colony) > 0)
                    .OrderByDescending(t => t.AnyThing?.MarketValue ?? 0f).FirstOrDefault();
                int leatherKept = 0;
                foreach (var t in deal.AllTradeables.ToList())
                {
                    if (t.IsCurrency || t.ThingDef == null) continue;
                    int have = t.CountHeldBy(Transactor.Colony);
                    if (have <= 0 || !ShouldSell(t.AnyThing)) continue;
                    if (t == spare) { have -= 1; if (have <= 0) continue; }
                    bool leather = false;
                    try { leather = t.ThingDef.IsLeather; } catch { }
                    if (leather) // keep some leather for making clothes
                    {
                        int keepL = Math.Min(have, Math.Max(0, 100 - leatherKept));
                        leatherKept += keepL; have -= keepL;
                        if (have <= 0) continue;
                    }
                    int sign = TradeSign(t, TradeAction.PlayerSells);
                    if (sign == 0 || !t.CanAdjustTo(sign * have).Accepted) continue;
                    t.AdjustTo(sign * have);
                    sold.Add(have + "x " + t.Label);
                }
                // surplus raw meat rots in about two days anyway: keep roughly three days' worth, sell the rest
                var meatOffers = deal.AllTradeables.Where(x => !x.IsCurrency && x.ThingDef != null && x.ThingDef.IsMeat && x.CountHeldBy(Transactor.Colony) > 0).ToList();
                int surplus = meatOffers.Sum(x => x.CountHeldBy(Transactor.Colony)) - 100;
                foreach (var t in meatOffers)
                {
                    if (surplus <= 0) break;
                    int n = Math.Min(t.CountHeldBy(Transactor.Colony), surplus);
                    int sign = TradeSign(t, TradeAction.PlayerSells);
                    if (sign == 0 || !t.CanAdjustTo(sign * n).Accepted) continue;
                    t.AdjustTo(sign * n);
                    sold.Add(n + "x " + t.Label);
                    surplus -= n;
                }
                SilverAfterDeal(deal);
                if (!deal.DoesTraderHaveEnoughSilver())
                {
                    // trader can't pay for everything: undo the sales, keep the loot for the next trader
                    foreach (var t in deal.AllTradeables) if (!t.IsCurrency && t.ActionToDo == TradeAction.PlayerSells) t.AdjustTo(0);
                    sold.Clear();
                    SilverAfterDeal(deal);
                }

                // buy: a gun if unarmed, medicine, food, ammo. Keep a fifth of her silver.
                int keep = Math.Max(0, SilverAfterDeal(deal) / 5);
                if (pawn.equipment?.Primary == null) Buy(deal, d => d.IsRangedWeapon && !IsLauncher(d), 1, keep, bought);
                Buy(deal, d => d.IsMedicine, 5 - CountOwned(d => d.IsMedicine), keep, bought,
                    t => t.ThingDef.GetStatValueAbstract(StatDefOf.MedicalPotency));
                if (MealsReady() < 4)
                    Buy(deal, d => d.IsIngestible && !d.IsDrug && d.ingestible != null && d.ingestible.preferability >= FoodPreferability.MealSimple, 8, keep, bought);
                var ammo = AmmoForGun();
                if (ammo.Count > 0) Buy(deal, d => ammo.Contains(d), 300 - CountOwned(d => ammo.Contains(d)), keep, bought);
                BuyMaterials(deal, keep, bought);

                if (sold.Count == 0 && bought.Count == 0)
                {
                    WriteLog("[trade] nothing worth trading with " + trader.LabelShort);
                    failedUntil["trade"] = Find.TickManager.TicksGame + TicksPerHour * 6; // don't walk back to the same trader for nothing
                    return false;
                }
                done = deal.TryExecute(out bool actuallyTraded) && actuallyTraded;
            }
            catch (Exception e) { Log.Warning("[AIPawn] trade failed: " + e.Message); done = false; }
            finally { try { TradeSession.Close(); } catch { } }
            if (done)
            {
                WriteLog("[trade] with " + trader.LabelShort + " | sold: " + (sold.Count > 0 ? string.Join(", ", sold) : "nothing") +
                         " | bought: " + (bought.Count > 0 ? string.Join(", ", bought) : "nothing"));
                Remember("traded with " + trader.LabelShort + (bought.Count > 0 ? ", bought " + string.Join(", ", bought) : ""));
                EnableWork("Hauling");
            }
            return done;
        }

        bool InCombat()
        {
            if (pawn.Drafted) return true;
            if (pawn.stances?.curStance is Stance_Busy) return true;
            var jd = pawn.CurJobDef;
            return jd == JobDefOf.AttackStatic || jd == JobDefOf.AttackMelee || jd == JobDefOf.Wait_Combat;
        }

        // =====================================================================
        // Combat movement: keep distance and use cover (no model needed, runs every ~2 s while fighting)
        // =====================================================================
        int lastCombatMoveTick = -999999;
        const int CombatMoveEveryTicks = 120;

        float WeaponRange()
        {
            try
            {
                var w = pawn.equipment?.Primary;
                if (w == null || !w.def.IsRangedWeapon) return 0f;
                return w.def.Verbs?.FirstOrDefault()?.range ?? 0f;
            }
            catch { return 0f; }
        }

        // higher = better place to stand: inside her weapon range but not too close, behind cover, still able to shoot
        float CombatCellScore(IntVec3 c, List<Pawn> enemies, float minDist, float maxDist)
        {
            var map = pawn.Map;
            float nearest = 9999f, cover = 0f, seen = 0f;
            int n = 0;
            foreach (var e in enemies)
            {
                float d = e.Position.DistanceTo(c);
                if (d < nearest) nearest = d;
                if (n >= 5) continue;
                n++;
                try { cover += CoverUtility.CalculateOverallBlockChance(c, e.Position, map); } catch { }
                if (d <= maxDist && GenSight.LineOfSight(c, e.Position, map, true)) seen = 1f;
            }
            if (n > 0) cover /= n;
            float distScore = nearest < minDist ? -2f * (minDist - nearest) / minDist   // too close: very bad
                            : nearest <= maxDist ? 1f                                    // sweet spot
                            : 0.3f;                                                      // safe but too far to shoot
            float shoot = seen > 0f ? 0.3f : -1.0f; // a spot she can't shoot from is useless
            // townsfolk between this spot and the closest enemy: she'd have to hold fire there, find a clear angle instead
            var closestEnemy = enemies.OrderBy(e => e.Position.DistanceTo(c)).FirstOrDefault();
            if (closestEnemy != null && seen > 0f && FriendlyInLine(closestEnemy, c)) shoot = -0.8f;
            float walk = c.DistanceTo(pawn.Position) / 40f;
            // inside a room or in a doorway looks like great cover, but it's a dead end: raiders just walk in and knife her
            float trap = 0f;
            if (c.GetDoor(map) != null) trap = -1.5f;
            else { var room = c.GetRoom(map); if (room != null && !room.PsychologicallyOutdoors) trap = -1.5f; }
            return distScore + cover * 1.5f + shoot - walk + trap;
        }

        int lastCombatRelocateTick = -999999, lastCombatAnchorTick = -999999, lastStandGroundLog = -999999;
        IntVec3 combatAnchor = IntVec3.Invalid;

        void CombatMove(int now)
        {
            if (!dangerActive || now - lastCombatMoveTick < CombatMoveEveryTicks) return;
            if (pawn.drafter == null || !pawn.Drafted || !weDrafted || pawn.Downed) return;
            lastCombatMoveTick = now;
            var map = pawn.Map;
            var enemies = Enemies(map, 90f);
            if (enemies.Count == 0) return;
            float nearest = enemies.Min(e => e.Position.DistanceTo(pawn.Position));

            float range = WeaponRange();
            if (range < 3f)
            {
                // melee or unarmed: don't stand next to gunmen; back off when they get close
                if (nearest < 12f && now - lastFleeTick > 600) { lastFleeTick = now; DoFlee(enemies, "(auto) backing off, no gun"); }
                return;
            }

            // Only melee attackers (and animals) are worth running from; gunmen are fought from cover.
            // Backing off from every rifleman made her run across the map without ever shooting.
            bool Melee(Pawn e) => e.RaceProps.Animal || e.equipment?.Primary == null || !e.equipment.Primary.def.IsRangedWeapon;
            float nearestMelee = enemies.Where(Melee).Select(e => e.Position.DistanceTo(pawn.Position)).DefaultIfEmpty(9999f).Min();
            // a knife-man already on top of her: running just hands him free hits from behind. Plant her feet and shoot him.
            if (nearestMelee < 7f)
            {
                var charger = enemies.Where(Melee).OrderBy(e => e.Position.DistanceTo(pawn.Position)).First();
                var cj = pawn.CurJob;
                if (!(cj?.def == JobDefOf.AttackStatic && cj.targetA.Thing == charger))
                {
                    var atk = JobMaker.MakeJob(JobDefOf.AttackStatic, charger);
                    atk.expiryInterval = 240;
                    if (Order(atk) && now - lastStandGroundLog > 600)
                    {
                        lastStandGroundLog = now;
                        WriteLog("[combat] " + charger.LabelShort + " charging in (" + (int)nearestMelee + " cells): standing and shooting him");
                    }
                }
                lastCombatRelocateTick = now;
                return;
            }
            // keep a real gap: knife-men well away, gunmen at least a dozen cells (but no running across the map: see the anchor below)
            GunStyle(range, out float keepFromGuns, out float keepFromMelee);
            // flamethrowers and incendiary guns: never step inside their reach, burns cost limbs
            var flamers = enemies.Where(Incendiary).ToList();
            float keepFromFlame = flamers.Count > 0 ? flamers.Max(e => EnemyRange(e)) + 5f : 0f;
            float nearestFlame = flamers.Count > 0 ? flamers.Min(e => e.Position.DistanceTo(pawn.Position)) : 9999f;
            bool tooClose = nearestMelee < keepFromMelee || nearest < keepFromGuns || nearestFlame < keepFromFlame;
            float minDist = Mathf.Max(keepFromGuns, nearestMelee < keepFromMelee ? keepFromMelee : 0f);
            if (nearestFlame < keepFromFlame) minDist = Mathf.Max(minDist, keepFromFlame);
            float maxDist = Mathf.Max(minDist + 4f, range * 0.9f);
            // she just moved: stay and shoot for a while, unless something is closing in fast
            if (now - lastCombatRelocateTick < 360 && !(nearestMelee < 8f || nearest < 6f)) return;
            // mid-shot and not in melee danger: don't interrupt the shot
            if (!tooClose && pawn.stances?.curStance is Stance_Busy) return;

            // stay near where the fight started (home, if she was there), never run off across the map
            if (!combatAnchor.IsValid || now - lastCombatAnchorTick > TicksPerHour)
            {
                var home = HomeCenter();
                combatAnchor = pawn.Position.DistanceTo(home) < 30f ? home : pawn.Position;
            }
            lastCombatAnchorTick = now;

            float curScore = CombatCellScore(pawn.Position, enemies, minDist, maxDist);
            var candidates = new List<(IntVec3 c, float s)>();
            var away = AwayDir(enemies);
            for (int i = 0; i < 90; i++)
            {
                var c = pawn.Position + new IntVec3(Rand.RangeInclusive(-14, 14), 0, Rand.RangeInclusive(-14, 14));
                if (!c.InBounds(map) || !c.Standable(map) || c.Fogged(map) || c == pawn.Position) continue;
                if (c.GetFirstPawn(map) != null || c.DistanceTo(combatAnchor) > 25f) continue;
                // backing off: only within ~60 degrees of straight away from them; changing cover: sideways is fine, never toward them.
                // Either way the path must not brush past an enemy.
                if (!SafeRetreatCell(c, enemies, away, tooClose ? 0.5f : -0.1f, 5f)) continue;
                candidates.Add((c, CombatCellScore(c, enemies, minDist, maxDist)));
            }
            foreach (var cand in candidates.OrderByDescending(x => x.s).Take(6))
            {
                if (cand.s < curScore + (tooClose ? 0.05f : 0.35f)) break; // not worth moving
                if (!pawn.CanReach(cand.c, PathEndMode.OnCell, Danger.Deadly)) continue;
                var j = JobMaker.MakeJob(JobDefOf.Goto, cand.c);
                j.locomotionUrgency = LocomotionUrgency.Sprint;
                if (Order(j))
                {
                    lastCombatRelocateTick = now;
                    WriteLog("[combat] " + (tooClose ? "enemy too close (" + (int)Math.Min(nearest, nearestMelee) + " cells), backing off" : "moving to better cover") + " -> " + cand.c);
                }
                return;
            }
        }

        void BattleBark(int now)
        {
            if (!dangerActive || now - lastBarkTick < BarkEveryTicks) return;
            if (!InCombat()) return;
            lastBarkTick = now;
            var pool = battleLines.Count > 0 ? battleLines
                : (AIPawnMod.Settings.speechLanguage ?? "").StartsWith("Thai", StringComparison.OrdinalIgnoreCase) ? FallbackBattleTh.ToList() : FallbackBattleEn.ToList();
            var choices = pool.Where(x => x != lastBark).ToList();
            if (choices.Count == 0) choices = pool;
            lastBark = choices.RandomElement();
            Say(lastBark);
        }

        // =====================================================================
        // Speech + memory helpers
        // =====================================================================
        void Say(string text)
        {
            var s = AIPawnMod.Settings;
            lastSayRealTime = Time.realtimeSinceStartup;
            speech = text;
            speechUntil = Time.realtimeSinceStartup + s.bubbleSeconds;
            if (s.showMessages) Messages.Message(pawn.LabelShort + ": \"" + text + "\"", pawn, MessageTypeDefOf.SilentInput, false);
            todayEvents.Add(Stamp() + " I said: " + text);
            Trim(todayEvents, 40);
            WriteLog(pawn.LabelShort + ": " + text);
        }

        void Remember(string what)
        {
            recentActions.Add(Stamp() + " " + what);
            Trim(recentActions, 10);
        }

        string Stamp()
        {
            var map = pawn?.Map ?? Find.CurrentMap;
            int day = Find.TickManager.TicksGame / TicksPerDay + 1;
            return "D" + day + " " + (map != null ? GenLocalDate.HourOfDay(map) + "h" : "");
        }

        static void Trim(List<string> l, int max) { while (l.Count > max) l.RemoveAt(0); }

        static string Cut(string s, int n) => string.IsNullOrEmpty(s) ? "" : (s.Length > n ? s.Substring(0, n) : s);

        static void WriteLog(string line)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath));
                File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "  " + line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        // =====================================================================
        // Speech bubble drawing
        // =====================================================================
        public override void GameComponentOnGUI()
        {
            if (speech == null || !AIPawnMod.Settings.showBubble) return;
            if (Time.realtimeSinceStartup > speechUntil) { speech = null; return; }
            if (Event.current.type != EventType.Repaint) return;
            if (pawn == null || !pawn.Spawned || pawn.Map != Find.CurrentMap || WorldRendererUtility.WorldRendered) return;

            Vector2 pos = GenMapUI.LabelDrawPosFor(pawn, 1.3f);
            var oldFont = Text.Font;
            var oldAnchor = Text.Anchor;
            Text.Font = GameFont.Small;
            float w = Mathf.Min(260f, Text.CalcSize(speech).x + 16f);
            float h = Text.CalcHeight(speech, w - 12f) + 8f;
            var rect = new Rect(pos.x - w / 2f, pos.y - h, w, h);
            Widgets.DrawBoxSolid(rect, new Color(1f, 1f, 1f, 0.92f));
            Widgets.DrawBox(rect, 1);
            GUI.color = Color.black;
            Text.Anchor = TextAnchor.MiddleCenter;
            Widgets.Label(rect.ContractedBy(4f), speech);
            GUI.color = Color.white;
            Text.Anchor = oldAnchor;
            Text.Font = oldFont;
        }
    }
}
