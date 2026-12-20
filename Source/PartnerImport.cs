using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AIPawn
{
    // Brings a character saved with EdB Prepare Carefully (a .pcc file) into the running game as Abel's lover.
    // Trigger: Mods/RimWorldAIPawn/bring_partner.txt holding the file name (e.g. "Shorty"). The file is
    // renamed to bring_partner.done.txt once the character has arrived, so it only happens once.
    // Prepare Carefully's own files are only read, never changed.
    public partial class PawnBrain
    {
        bool partnerChecked;

        void PartnerImportTick()
        {
            if (partnerChecked || pawn?.Map == null || !pawn.Spawned) return;
            partnerChecked = true;
            string trigger = Path.Combine(AIPawnMod.RootDir, "bring_partner.txt");
            try
            {
                if (!File.Exists(trigger)) return;
                string name = File.ReadAllLines(trigger).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("#"));
                if (string.IsNullOrEmpty(name)) return;
                if (!name.EndsWith(".pcc", StringComparison.OrdinalIgnoreCase)) name += ".pcc";
                string path = Path.Combine(GenFilePaths.SaveDataFolderPath, "PrepareCarefully", name);
                if (!File.Exists(path)) { WriteLog("[partner] could not find " + path); return; }
                var p = ImportPcCharacter(path);
                if (p == null) return;
                File.Move(trigger, Path.Combine(AIPawnMod.RootDir, "bring_partner.done.txt"), true);
            }
            catch (Exception e) { Log.Warning("[AIPawn] partner import failed: " + e); WriteLog("[partner] import failed: " + e.Message); }
        }

        static string Txt(XmlNode n, string child) => n.SelectSingleNode(child)?.InnerText?.Trim() ?? "";

        static Color ParseRgba(string s, Color fallback)
        {
            try
            {
                int a = s.IndexOf('('), b = s.IndexOf(')');
                var parts = s.Substring(a + 1, b - a - 1).Split(',').Select(x => float.Parse(x.Trim(), CultureInfo.InvariantCulture)).ToArray();
                return new Color(parts[0], parts[1], parts[2], parts.Length > 3 ? parts[3] : 1f);
            }
            catch { return fallback; }
        }

        Pawn ImportPcCharacter(string path)
        {
            var doc = new XmlDocument();
            doc.Load(path);
            var x = doc.SelectSingleNode("//pawn");
            if (x == null) { WriteLog("[partner] no character in " + Path.GetFileName(path)); return null; }
            var map = pawn.Map;

            string first = Txt(x, "firstName"), nick = Txt(x, "nickName"), last = Txt(x, "lastName");
            // already here (imported before, or the save already has them): just make sure they're together
            var existing = map.mapPawns.AllPawnsSpawned.FirstOrDefault(o => o.Name is NameTriple nt && nt.First == first && nt.Last == last);
            if (existing != null)
            {
                if (!existing.relations.DirectRelationExists(PawnRelationDefOf.Lover, pawn)) existing.relations.AddDirectRelation(PawnRelationDefOf.Lover, pawn);
                WriteLog("[partner] " + existing.LabelShort + " is already here");
                return existing;
            }

            string headName = Txt(x, "headType"), bodyName = Txt(x, "bodyType");
            string g = Txt(x, "gender");
            Gender gender = g == "Female" || (g == "" && (headName.StartsWith("Female") || bodyName == "Female")) ? Gender.Female : Gender.Male;
            float bio = 30f, chrono = 30f;
            if (long.TryParse(Txt(x, "biologicalAgeInTicks"), out long bt)) bio = bt / 3600000f;
            if (long.TryParse(Txt(x, "chronologicalAgeInTicks"), out long ct)) chrono = Math.Max(bio, ct / 3600000f);

            var req = new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
                forceGenerateNewPawn: true, canGeneratePawnRelations: false, colonistRelationChanceFactor: 0f,
                fixedBiologicalAge: bio, fixedChronologicalAge: chrono, fixedGender: gender);
            var p = PawnGenerator.GeneratePawn(req);

            p.Name = new NameTriple(first, string.IsNullOrEmpty(nick) ? first : nick, last);

            // story
            var child = DefDatabase<BackstoryDef>.GetNamedSilentFail(Txt(x, "childhood"));
            var adult = DefDatabase<BackstoryDef>.GetNamedSilentFail(Txt(x, "adulthood"));
            if (child != null) p.story.Childhood = child;
            if (adult != null) p.story.Adulthood = adult;

            foreach (var t in p.story.traits.allTraits.ToList()) p.story.traits.RemoveTrait(t);
            foreach (XmlNode li in x.SelectNodes("traits/li"))
            {
                var td = DefDatabase<TraitDef>.GetNamedSilentFail(Txt(li, "def"));
                if (td == null) continue;
                int.TryParse(Txt(li, "degree"), out int deg);
                try { p.story.traits.GainTrait(new Trait(td, deg, true)); } catch { }
            }

            // looks
            var body = DefDatabase<BodyTypeDef>.GetNamedSilentFail(bodyName);
            var head = DefDatabase<HeadTypeDef>.GetNamedSilentFail(headName);
            var hair = DefDatabase<HairDef>.GetNamedSilentFail(Txt(x, "hairDef"));
            if (body != null) p.story.bodyType = body;
            if (head != null) p.story.headType = head;
            if (hair != null) p.story.hairDef = hair;
            p.story.HairColor = ParseRgba(Txt(x, "hairColor"), p.story.HairColor);
            p.story.skinColorOverride = ParseRgba(Txt(x, "skinColor"), p.story.SkinColor);
            try
            {
                var beard = DefDatabase<BeardDef>.GetNamedSilentFail(Txt(x, "beard"));
                if (beard != null && p.style != null) p.style.beardDef = beard;
            }
            catch { }

            // skills
            foreach (XmlNode li in x.SelectNodes("skills/li"))
            {
                var sd = DefDatabase<SkillDef>.GetNamedSilentFail(Txt(li, "name"));
                if (sd == null) continue;
                var rec = p.skills.GetSkill(sd);
                if (rec == null || rec.TotallyDisabled) continue;
                if (int.TryParse(Txt(li, "value"), out int lv)) rec.Level = Mathf.Clamp(lv, 0, 20);
                if (Enum.TryParse(Txt(li, "passion"), out Passion pa)) rec.passion = pa;
                rec.xpSinceLastLevel = 0f;
            }

            // a fresh, healthy body: no random old wounds or illnesses from generation
            foreach (var h in p.health.hediffSet.hediffs.Where(h => h.def.isBad).ToList())
                try { p.health.RemoveHediff(h); } catch { }

            // clothes from the file
            try
            {
                p.apparel.DestroyAll();
                foreach (XmlNode li in x.SelectNodes("apparel/li"))
                {
                    var ad = DefDatabase<ThingDef>.GetNamedSilentFail(Txt(li, "apparel"));
                    if (ad == null || !ad.IsApparel) continue;
                    var stuff = ad.MadeFromStuff ? (DefDatabase<ThingDef>.GetNamedSilentFail(Txt(li, "stuff")) ?? GenStuff.DefaultStuffFor(ad)) : null;
                    var a = (Apparel)ThingMaker.MakeThing(ad, stuff);
                    if (Enum.TryParse(Txt(li, "quality"), out QualityCategory q)) a.TryGetComp<CompQuality>()?.SetQuality(q, ArtGenerationContext.Colony);
                    if (ApparelUtility.HasPartsToWear(p, ad)) p.apparel.Wear(a, false);
                }
            }
            catch (Exception e) { Log.Warning("[AIPawn] partner apparel: " + e.Message); }

            try { if (pawn.Ideo != null && p.ideo != null) p.ideo.SetIdeo(pawn.Ideo); } catch { }

            // arrive next to her home
            var home = HomeCenter();
            if (!CellFinder.TryFindRandomCellNear(home, map, 6, c => c.Standable(map) && !c.Fogged(map) && c.GetFirstPawn(map) == null, out var cell))
                cell = pawn.Position;
            GenSpawn.Spawn(p, cell, map);

            p.relations.AddDirectRelation(PawnRelationDefOf.Lover, pawn);
            Messages.Message(p.LabelShort + " has found " + pawn.LabelShort + " and moved in.", p, MessageTypeDefOf.PositiveEvent);
            WriteLog("[partner] " + p.Name.ToStringFull + " arrived from Prepare Carefully and moved in with Abel");
            Remember(p.LabelShort + ", my love, found me and moved in with me");
            return p;
        }

        // her lover, if they're on this map
        Pawn Partner()
        {
            try
            {
                return pawn.relations?.DirectRelations
                    .Where(r => r.def == PawnRelationDefOf.Lover || r.def == PawnRelationDefOf.Fiance || r.def == PawnRelationDefOf.Spouse)
                    .Select(r => r.otherPawn).FirstOrDefault(o => o != null && !o.Dead && o.Spawned && o.Map == pawn.Map);
            }
            catch { return null; }
        }

        void PartnerSituation(List<string> list)
        {
            var o = Partner();
            if (o == null) return;
            string him = o.gender == Gender.Female ? "her" : "him";
            bool tended = !o.health.HasHediffsNeedingTend();
            string state = o.Downed && !o.InBed() ? "is down on the ground and needs help NOW" :
                           o.Downed ? (tended ? "is down but safe in bed and tended: nothing more to do for " + him + " right now, let " + him + " rest and get on with your day (a short chat now and then is nice)"
                                              : "is down in bed with untended wounds (tending happens on its own)") :
                           o.health.HasHediffsNeedingTend() ? "is hurt" :
                           o.InMentalState ? "is having a breakdown (" + (o.MentalStateDef?.label ?? "losing it") + ")" : !RestUtility.Awake(o) ? "is asleep" : "is fine";
            list.Add("Your lover " + o.LabelShort + " lives with you and " + state + " (" + (int)o.Position.DistanceTo(pawn.Position) + " cells away).");
            try
            {
                // what's in his blood and lungs: drugs, booze, overdose, addiction, smoke
                var notes = new List<string>();
                foreach (var h in o.health.hediffSet.hediffs)
                {
                    string dn = h.def.defName;
                    bool chem = h is Hediff_Addiction || h.def == HediffDefOf.DrugOverdose || dn.Contains("High") || dn.Contains("Tolerance")
                                || dn.Contains("Hangover") || dn.Contains("Withdraw") || dn.Contains("Alcohol");
                    bool lungs = dn == "SmokeInhalation" || h.def == HediffDefOf.ToxicBuildup;
                    if (chem || (lungs && h.Severity >= 0.2f)) notes.Add(h.LabelCap.ToString().ToLowerInvariant());
                }
                if (notes.Count > 0)
                    list.Add(o.LabelShort + "'s health right now: " + string.Join(", ", notes.Distinct().Take(5)) +
                             ". You can say what you think about it (drugs, smoke). Withdrawal and overdose only pass with time and rest; no medicine fixes them, so don't hover.");
            }
            catch { }
            int since = Find.TickManager.TicksGame - lastPartnerChatTick;
            if (RestUtility.Awake(o) && !o.Downed && since > TicksPerHour * 8)
                list.Add("You haven't talked with " + o.LabelShort + " for a while: go chat with " + him + " (chat " + o.LabelShort + "), it would cheer you both up.");
        }

        // ---------------------------------------------------------------------
        // looking after each other: she patches him up and carries him to bed, he fights beside her
        // ---------------------------------------------------------------------
        int lastPartnerChatTick = -999999, lastPartnerCareLog = -999999;
        bool partnerDraftedByUs, partnerWorkChecked;

        void PartnerCare(int now)
        {
            var o = Partner();
            if (o == null) return;
            try
            {
                // once per session: make sure he patches her up, rescues her and fights fires too (only switches on what was off)
                if (!partnerWorkChecked && o.workSettings != null && o.workSettings.EverWork)
                {
                    partnerWorkChecked = true;
                    foreach (var wn in new[] { "Doctor", "Firefighter", "Research" })
                    {
                        var w = DefDatabase<WorkTypeDef>.GetNamedSilentFail(wn);
                        if (w != null && !o.WorkTypeIsDisabled(w) && o.workSettings.GetPriority(w) == 0) o.workSettings.SetPriority(w, 1);
                    }
                }

                // a fight: he grabs his gun and stands with her; afterwards he goes back to what he was doing
                if (dangerActive)
                {
                    if (!o.Drafted && !o.Downed && !o.InMentalState && o.drafter != null && !o.WorkTagIsDisabled(WorkTags.Violent) && o.Position.DistanceTo(pawn.Position) < 60f)
                    {
                        o.drafter.Drafted = true;
                        partnerDraftedByUs = true;
                        LogPartner(now, "[partner] " + o.LabelShort + " grabs a gun and fights beside her", true);
                    }
                    return;
                }
                if (partnerDraftedByUs)
                {
                    partnerDraftedByUs = false;
                    if (o.Drafted && o.drafter != null) o.drafter.Drafted = false;
                }

                if (pawn.Downed || pawn.Drafted || pawn.InMentalState || HealthPct() < 0.5f) return;
                var job = pawn.CurJob?.def;
                if (job == JobDefOf.Rescue || job == JobDefOf.TendPatient) return;
                if (job == JobDefOf.BeatFire && !(o.Downed && !o.InBed())) return; // fire can wait while he lies on the ground

                // he's down: carry him to a bed, weighing fire and smoke where he lies against where the bed is
                if (o.Downed && !o.InBed())
                {
                    float here = SmokeDanger(o.Position, out _);
                    Building_Bed bed = null; float bedDanger = 999f; string bedWhy = "";
                    var first = RestUtility.FindBedFor(o, pawn, false);
                    var options = new List<Building_Bed>();
                    if (first != null) options.Add(first);
                    try { options.AddRange(pawn.Map.listerBuildings.AllBuildingsColonistOfClass<Building_Bed>().Where(b => b != first && !b.ForPrisoners && b.AnyUnoccupiedSleepingSlot)); } catch { }
                    foreach (var b in options)
                    {
                        if (!pawn.CanReserveAndReach(b, PathEndMode.Touch, Danger.Some)) continue;
                        float dg = SmokeDanger(b.Position, out string why);
                        if (dg < bedDanger) { bed = b; bedDanger = dg; bedWhy = why; }
                        if (dg <= 0f) break;
                    }
                    string him = o.gender == Gender.Female ? "her" : "him";
                    if (bed != null && bedDanger > 0f && bedDanger >= here)
                    {
                        // the bed is in a smoky or burning room and he's no worse off where he is: wait for it to clear
                        LogPartner(now, "[partner] " + o.LabelShort + " is down, but the bed is " + bedWhy + " -> keeping " + him + " out here until it clears", false);
                        bed = null;
                    }
                    if (bed != null && pawn.CanReserveAndReach(o, PathEndMode.OnCell, Danger.Some))
                    {
                        var j = JobMaker.MakeJob(JobDefOf.Rescue, o, bed);
                        j.count = 1;
                        if (Order(j)) { LogPartner(now, "[partner] " + o.LabelShort + " is down -> carrying " + him + " to bed" + (here > 0f ? " (out of the smoke)" : ""), true); return; }
                    }
                }

                // he's hurt and lying down: patch him up
                if ((o.Downed || o.InBed()) && o.health.HasHediffsNeedingTend() && !pawn.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)
                    && pawn.CanReserveAndReach(o, PathEndMode.Touch, Danger.Some))
                {
                    Thing med = null;
                    UnforbidMedicine();
                    try { med = HealthAIUtility.FindBestMedicine(pawn, o); } catch { }
                    var j = med != null ? JobMaker.MakeJob(JobDefOf.TendPatient, o, med) : JobMaker.MakeJob(JobDefOf.TendPatient, o);
                    if (med != null) { try { j.count = Medicine.GetMedicineCountToFullyHeal(o); } catch { j.count = 1; } }
                    if (Order(j)) LogPartner(now, "[partner] tending " + o.LabelShort + "'s wounds", false);
                }
            }
            catch (Exception e) { Log.Warning("[AIPawn] partner care: " + e.Message); }
        }

        // Sometimes the model thinks out loud and runs out of room before writing its JSON answer.
        // The decision is usually in there ("I think \"rest\" is appropriate"): take the last action it named.
        Dictionary<string, object> SalvageFromThinking(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string best = null; int bestAt = -1;
            foreach (var a in Actions)
            {
                foreach (var form in new[] { "\"" + a + "\"", "'" + a + "'", "`" + a + "`" })
                {
                    int i = text.LastIndexOf(form, StringComparison.OrdinalIgnoreCase);
                    if (i > bestAt) { bestAt = i; best = a; }
                }
            }
            if (best == null)
            {
                // not quoted: trust only the action names nobody says by accident (tend_self, find_shelter ...)
                foreach (var a in Actions)
                {
                    if (a.IndexOf('_') < 0) continue;
                    int i = text.LastIndexOf(a, StringComparison.OrdinalIgnoreCase);
                    if (i > bestAt) { bestAt = i; best = a; }
                }
            }
            if (best == null) return null;
            // a short thought: the sentence around that choice
            int s = Math.Max(0, text.LastIndexOfAny(new[] { '.', '\n' }, Math.Max(0, bestAt - 1)) + 1);
            int e = text.IndexOfAny(new[] { '.', '\n' }, bestAt);
            string thought = (e > s ? text.Substring(s, e - s) : text.Substring(s)).Replace("\\n", " ").Replace("\\\"", "\"").Trim();
            WriteLog("[salvage] her answer got cut off while thinking; she had settled on \"" + best + "\"");
            return new Dictionary<string, object> { { "action", best }, { "think", thought.Length > 200 ? thought.Substring(0, 200) : thought } };
        }

        // ---------------------------------------------------------------------
        // smoke (Combat Extended's black smoke from fires) and fire in a room: 0 = clean
        // ---------------------------------------------------------------------
        static ThingDef smokeDef;
        static bool smokeLooked;

        float SmokeDanger(IntVec3 c, out string why)
        {
            why = "";
            var map = pawn.Map;
            if (map == null || !c.InBounds(map)) return 0f;
            if (!smokeLooked) { smokeLooked = true; smokeDef = DefDatabase<ThingDef>.GetNamedSilentFail("Gas_BlackSmoke"); }
            IEnumerable<IntVec3> cells;
            var room = c.GetRoom(map);
            if (room != null && !room.PsychologicallyOutdoors && room.CellCount <= 300) cells = room.Cells;
            else cells = GenRadial.RadialCellsAround(c, 3f, true).Where(x => x.InBounds(map));
            int n = 0, smoky = 0, fire = 0;
            foreach (var x in cells)
            {
                n++;
                var things = x.GetThingList(map);
                for (int i = 0; i < things.Count; i++)
                {
                    if (things[i] is Fire) fire++;
                    else if (smokeDef != null && things[i].def == smokeDef) smoky++;
                }
            }
            if (n == 0) return 0f;
            float smokeFrac = smoky / (float)n;
            if (fire > 0) why = "on fire";
            else if (smokeFrac > 0.5f) why = "full of smoke";
            else if (smokeFrac > 0.15f) why = "smoky";
            return fire * 3f + (smokeFrac > 0.15f ? smokeFrac * 5f : 0f);
        }

        void SmokeSituation(List<string> list)
        {
            var bed = pawn.ownership?.OwnedBed;
            var spot = bed != null && bed.Spawned && bed.Map == pawn.Map ? bed.Position : HomeCenter();
            if (SmokeDanger(spot, out string why) > 0f && why.Length > 0)
                list.Add("Your home is " + why + ": sleeping or carrying anyone in there means smoke in the lungs. Weigh it: wait outside until it clears, or go in only if outside is worse.");
            if (SmokeDanger(pawn.Position, out string here) > 0f && here.Length > 0 && !pawn.Position.UsesOutdoorTemperature(pawn.Map))
                list.Add("The room you are in is " + here + ": get out to fresh air.");
        }

        void LogPartner(int now, string line, bool remember)
        {
            if (now - lastPartnerCareLog < 1200) return;
            lastPartnerCareLog = now;
            WriteLog(line);
            if (remember) Remember(line.Replace("[partner] ", ""));
        }
    }
}
