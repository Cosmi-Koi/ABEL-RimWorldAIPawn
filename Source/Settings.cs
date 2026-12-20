using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace AIPawn
{
    public enum ApiMode { OpenAICompatible, OllamaNative }

    public class AIPawnSettings : ModSettings
    {
        public string endpoint = "http://localhost:1234/v1";
        public ApiMode apiMode = ApiMode.OpenAICompatible;
        public string model = "qwen3.5-9b";
        public float temperature = 0.8f;
        public int contextSize = 8192;
        public int timeoutSeconds = 120;
        public bool disableThinking = true;
        public float decideEveryHours = 2f;
        public string speechLanguage = "English";
        public bool showBubble = true;
        public float bubbleSeconds = 8f;
        public bool showMessages = false;
        public float fleeHealth = 0.45f;
        public bool keepSkillsMaxed = false; // off for a fair game; the player can turn it on
        public bool aiEnabled = true;
        public bool followSchedule = true;
        public bool debugLog = false;

        public override void ExposeData()
        {
            Scribe_Values.Look(ref endpoint, "endpoint", "http://localhost:1234/v1");
            Scribe_Values.Look(ref apiMode, "apiMode", ApiMode.OpenAICompatible);
            Scribe_Values.Look(ref model, "model", "qwen3.5-9b");
            Scribe_Values.Look(ref temperature, "temperature", 0.8f);
            Scribe_Values.Look(ref contextSize, "contextSize", 8192);
            Scribe_Values.Look(ref timeoutSeconds, "timeoutSeconds", 120);
            Scribe_Values.Look(ref disableThinking, "disableThinking", true);
            Scribe_Values.Look(ref decideEveryHours, "decideEveryHours", 2f);
            Scribe_Values.Look(ref speechLanguage, "speechLanguage", "English");
            Scribe_Values.Look(ref showBubble, "showBubble", true);
            Scribe_Values.Look(ref bubbleSeconds, "bubbleSeconds", 8f);
            Scribe_Values.Look(ref showMessages, "showMessages", false);
            Scribe_Values.Look(ref fleeHealth, "fleeHealth", 0.45f);
            Scribe_Values.Look(ref keepSkillsMaxed, "keepSkillsMaxed", false);
            Scribe_Values.Look(ref aiEnabled, "aiEnabled", true);
            Scribe_Values.Look(ref followSchedule, "followSchedule", true);
            Scribe_Values.Look(ref debugLog, "debugLog", false);
        }
    }

    public class AIPawnMod : Mod
    {
        public static AIPawnSettings Settings;
        public static AIPawnMod Instance;
        Vector2 scroll;
        float viewHeight = 1100f;
        string ctxBuf, timeoutBuf;

        public AIPawnMod(ModContentPack content) : base(content)
        {
            Instance = this;
            Settings = GetSettings<AIPawnSettings>();
        }

        public static string RootDir => Instance?.Content?.RootDir ?? "";

        public override string SettingsCategory() => "AI Pawn (Local LLM)";

        public override void DoSettingsWindowContents(Rect inRect)
        {
            var s = Settings;
            Rect view = new Rect(0f, 0f, inRect.width - 20f, viewHeight);
            Widgets.BeginScrollView(inRect, ref scroll, view);
            var l = new Listing_Standard();
            l.Begin(view);

            Text.Font = GameFont.Medium;
            l.Label("1) Model server / เซิร์ฟเวอร์โมเดล");
            Text.Font = GameFont.Small;
            if (l.ButtonText("Preset: LM Studio (http://localhost:1234/v1)"))
            { s.apiMode = ApiMode.OpenAICompatible; s.endpoint = "http://localhost:1234/v1"; }
            if (l.ButtonText("Preset: Ollama (http://localhost:11434)"))
            { s.apiMode = ApiMode.OllamaNative; s.endpoint = "http://localhost:11434"; if (s.model == "qwen3.5-9b") s.model = "qwen3.5:9b"; }
            l.Label("API: " + (s.apiMode == ApiMode.OllamaNative ? "Ollama" : "OpenAI-compatible (LM Studio)"));
            s.endpoint = l.TextEntryLabeled("Server URL / ที่อยู่เซิร์ฟเวอร์", s.endpoint);
            s.model = l.TextEntryLabeled("Model name / ชื่อโมเดล", s.model);

            if (l.ButtonText("Find models on server / ค้นหาโมเดลในเซิร์ฟเวอร์")) ModelLister.Start();
            if (!string.IsNullOrEmpty(ModelLister.status)) l.Label("   " + ModelLister.status);
            var models = ModelLister.models;
            if (models != null && models.Count > 0)
            {
                foreach (var m in models.Take(8))
                    if (l.ButtonText((m == s.model ? "✓ " : "Use: ") + m)) s.model = m;
            }

            if (l.ButtonText("Test connection / ทดสอบการเชื่อมต่อ"))
                PawnBrain.StartTest();
            if (!string.IsNullOrEmpty(PawnBrain.testStatus)) l.Label("   " + PawnBrain.testStatus);

            l.CheckboxLabeled("Turn off 'thinking' (much faster) / ปิดโหมดคิดยาว (เร็วขึ้นมาก)", ref s.disableThinking);
            l.Label("Context size (Ollama only; in LM Studio set it when loading the model): " + s.contextSize);
            ctxBuf = ctxBuf ?? s.contextSize.ToString();
            l.IntEntry(ref s.contextSize, ref ctxBuf);
            l.Label("Timeout seconds / รอคำตอบสูงสุด (วินาที): " + s.timeoutSeconds);
            timeoutBuf = timeoutBuf ?? s.timeoutSeconds.ToString();
            l.IntEntry(ref s.timeoutSeconds, ref timeoutBuf);
            l.Label("Creativity (temperature): " + s.temperature.ToString("0.00"));
            s.temperature = l.Slider(s.temperature, 0.1f, 1.5f);

            l.GapLine();
            Text.Font = GameFont.Medium;
            l.Label("2) Behaviour / พฤติกรรม");
            Text.Font = GameFont.Small;
            l.CheckboxLabeled("AI is ON / เปิดให้ AI คุม", ref s.aiEnabled);
            l.Label("Think every (in-game hours) / คิดใหม่ทุกกี่ชั่วโมงในเกม: " + s.decideEveryHours.ToString("0.0"));
            s.decideEveryHours = l.Slider(s.decideEveryHours, 0.5f, 12f);
            l.CheckboxLabeled("Follow the Schedule tab (sleep / work / recreation hours) / ทำตามตารางเวลาในแท็บ Schedule", ref s.followSchedule);
            l.Label("Run away when health below / หนีเมื่อเลือดต่ำกว่า: " + (s.fleeHealth * 100f).ToString("0") + "%");
            s.fleeHealth = l.Slider(s.fleeHealth, 0.1f, 0.9f);
            s.speechLanguage = l.TextEntryLabeled("Speech language / ภาษาที่พูด", s.speechLanguage);
            l.CheckboxLabeled("Show speech above head / แสดงคำพูดเหนือหัว", ref s.showBubble);
            l.Label("Speech shows for (seconds): " + s.bubbleSeconds.ToString("0"));
            s.bubbleSeconds = l.Slider(s.bubbleSeconds, 3f, 20f);
            l.CheckboxLabeled("Also show speech as top-left message / แสดงเป็นข้อความมุมซ้ายบนด้วย", ref s.showMessages);
            l.CheckboxLabeled("Keep her skills at max (20, double passion) / ให้สกิลเต็มตลอด", ref s.keepSkillsMaxed);
            l.CheckboxLabeled("Debug log (writes prompts too) / บันทึกละเอียด", ref s.debugLog);

            l.GapLine();
            Text.Font = GameFont.Medium;
            l.Label("3) In this game / ในเกมนี้");
            Text.Font = GameFont.Small;
            var brain = Current.Game?.GetComponent<PawnBrain>();
            if (brain == null)
            {
                l.Label("Load a game to pick the AI pawn. / โหลดเซฟก่อนถึงจะเลือกตัวละครได้");
            }
            else
            {
                l.Label("AI pawn now / ตัวที่ AI คุมตอนนี้: " + (brain.pawn != null ? brain.pawn.LabelShort : "(none / ยังไม่มี)"));
                l.Label("Status: " + brain.statusLine);
                var map = Find.CurrentMap;
                if (map != null)
                {
                    foreach (var p in map.mapPawns.FreeColonistsSpawned.ToList())
                        if (p != brain.pawn && l.ButtonText("Let AI control / ให้ AI คุม: " + p.LabelShort))
                            brain.SetPawn(p);
                }
                if (brain.pawn != null)
                {
                    if (l.ButtonText("Max her skills now / ปรับสกิลให้เต็มเดี๋ยวนี้")) brain.MaxSkills(true);
                    if (l.ButtonText("Think now / ให้คิดเดี๋ยวนี้")) brain.RequestDecision("The player asked you to think about what to do next.");
                    if (l.ButtonText("Forget everything (memory reset) / ล้างความจำ")) brain.ResetMemory();
                }
            }
            l.GapLine();
            Text.Font = GameFont.Medium;
            l.Label("4) Character / ตัวละคร");
            Text.Font = GameFont.Small;
            CharacterEditor(l);

            l.GapLine();
            l.Label("Speech log / บันทึกคำพูด: " + PawnBrain.LogPath);

            viewHeight = l.CurHeight + 40f;
            l.End();
            Widgets.EndScrollView();
        }

        // ---------------------------------------------------------------------
        // write who the AI pawn is, right here in the game: no file editing needed
        // ---------------------------------------------------------------------
        string charBuf;
        Vector2 charScroll;
        string charStatus = "";

        static string ReadText(string path)
        {
            try { return System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path, System.Text.Encoding.UTF8) : null; }
            catch { return null; }
        }

        void CharacterEditor(Listing_Standard l)
        {
            bool own = System.IO.File.Exists(PawnBrain.UserPersonalityPath);
            l.Label(own ? "In use: your own character (saved outside the mod folder, safe from updates)"
                        : "In use: Abel, the example character. Write your own below and press Save.");
            l.Label("/ ใช้อยู่: " + (own ? "ตัวละครของคุณเอง (เก็บนอกโฟลเดอร์ม็อด อัปเดตม็อดแล้วไม่หาย)" : "Abel ตัวอย่าง เขียนของตัวเองด้านล่างแล้วกด Save"));

            if (charBuf == null) charBuf = ReadText(PawnBrain.ActivePersonalityPath) ?? "";
            // a text box that grows with the text, inside its own scroll area
            Rect box = l.GetRect(320f);
            float innerW = box.width - 16f;
            float innerH = Mathf.Max(box.height, Text.CalcHeight(charBuf, innerW) + 40f);
            Widgets.BeginScrollView(box, ref charScroll, new Rect(0f, 0f, innerW, innerH));
            charBuf = Widgets.TextArea(new Rect(0f, 0f, innerW, innerH), charBuf, false);
            Widgets.EndScrollView();
            int len = charBuf.Trim().Length;
            l.Label(len + " / " + PawnBrain.PersonalityMaxChars + " characters" +
                    (len > PawnBrain.PersonalityMaxChars ? "  (too long: the end will be cut off / ยาวเกิน ส่วนท้ายจะถูกตัด)" : ""));

            if (l.ButtonText("Save as my character / บันทึกเป็นตัวละครของฉัน"))
            {
                try
                {
                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PawnBrain.UserPersonalityPath));
                    System.IO.File.WriteAllText(PawnBrain.UserPersonalityPath, charBuf, new System.Text.UTF8Encoding(false));
                    charStatus = "Saved. She uses it from her next decision. / บันทึกแล้ว ใช้ตั้งแต่การตัดสินใจครั้งถัดไป";
                }
                catch (System.Exception e) { charStatus = "Could not save: " + e.Message; }
            }
            if (l.ButtonText("Start from the blank template / เริ่มจากแบบฟอร์มเปล่า"))
            {
                var t = ReadText(System.IO.Path.Combine(RootDir, "personality_template.txt"));
                if (t != null) { charBuf = t; charStatus = "Template loaded: fill it in, then Save. / โหลดแบบฟอร์มแล้ว กรอกแล้วกด Save"; }
            }
            if (l.ButtonText("Load Abel (example) / โหลด Abel (ตัวอย่าง)"))
            {
                var t = ReadText(PawnBrain.ModPersonalityPath);
                if (t != null) { charBuf = t; charStatus = "Abel loaded into the box (not saved yet). / โหลด Abel ลงช่องแล้ว (ยังไม่ได้บันทึก)"; }
            }
            if (l.ButtonText("Load Abel in Thai (example) / โหลด Abel ภาษาไทย (ตัวอย่าง)"))
            {
                var t = ReadText(System.IO.Path.Combine(RootDir, "personality_thai.txt"));
                if (t != null) { charBuf = t; charStatus = "Thai Abel loaded into the box (not saved yet). / โหลด Abel ภาษาไทยลงช่องแล้ว"; }
            }
            if (own && l.ButtonText("Go back to Abel (keeps a backup of yours) / กลับไปใช้ Abel (สำรองของเดิมไว้)"))
            {
                try
                {
                    string bak = PawnBrain.UserPersonalityPath + ".bak";
                    System.IO.File.Copy(PawnBrain.UserPersonalityPath, bak, true);
                    System.IO.File.Delete(PawnBrain.UserPersonalityPath);
                    charBuf = ReadText(PawnBrain.ModPersonalityPath) ?? "";
                    charStatus = "Back to Abel. Your character was kept as " + bak;
                }
                catch (System.Exception e) { charStatus = "Could not switch: " + e.Message; }
            }
            if (!string.IsNullOrEmpty(charStatus)) l.Label(charStatus);
            l.Label("Tip: the example lines matter most, the model copies their tone. Her name, gender and age come from the game.");
            l.Label("File / ไฟล์: " + PawnBrain.ActivePersonalityPath);
        }
    }
}
