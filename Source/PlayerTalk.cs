using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace AIPawn
{
    // The player can type what they want her to do: a button on her ("Tell ..."), a text box, and the request
    // stays in her prompt for a few in-game hours. She still decides how (and may say no when it's deadly).
    public partial class PawnBrain
    {
        public string playerRequest = "";
        public int playerRequestTick = -999999;
        const int PlayerRequestHours = 6;

        public bool PlayerRequestActive() =>
            !string.IsNullOrEmpty(playerRequest) && Find.TickManager.TicksGame - playerRequestTick < PlayerRequestHours * TicksPerHour;

        // the first two hours: her own chores step back for the request (after that the autopilot runs normally again,
        // so a plain "hi" can't leave her idle all day)
        bool PlayerRequestFresh() =>
            PlayerRequestActive() && Find.TickManager.TicksGame - playerRequestTick < 2 * TicksPerHour;

        public void PlayerSays(string text)
        {
            text = (text ?? "").Trim().Replace("\n", " ");
            if (text.Length == 0) return;
            if (text.Length > 240) text = text.Substring(0, 240);
            playerRequest = text;
            playerRequestTick = Find.TickManager.TicksGame;
            WriteLog("[player] " + text);
            Remember("the player asked me: " + text);
            RequestDecision("PLAYER: the player asks you: \"" + text + "\". Answer them in 'say' and pick the action that does it.");
        }

        public void ClearPlayerRequest()
        {
            if (string.IsNullOrEmpty(playerRequest)) return;
            WriteLog("[player] request dropped: " + playerRequest);
            playerRequest = "";
        }

        void PlayerRequestSection(System.Text.StringBuilder sb)
        {
            if (!PlayerRequestActive()) return;
            int hours = (Find.TickManager.TicksGame - playerRequestTick) / TicksPerHour;
            sb.AppendLine("## Request from the player" + (hours > 0 ? " (" + hours + "h ago)" : " (just now)"));
            sb.AppendLine("\"" + playerRequest + "\"");
            sb.AppendLine("Do it if you can: choose the action that does it. If it is impossible or would get you killed right now, say why in 'say'. Danger, bleeding and starving still come first.");
            sb.AppendLine("If it was only a greeting or a question, answering it in 'say' is enough: then carry on with your own day. Once it is done, go back to your own plans.");
            sb.AppendLine();
        }

        void ExposePlayerTalk()
        {
            Scribe_Values.Look(ref playerRequest, "playerRequest", "");
            Scribe_Values.Look(ref playerRequestTick, "playerRequestTick", -999999);
            if (playerRequest == null) playerRequest = "";
        }

        public Command_Action TellGizmo()
        {
            var tex = TexCommand.GatherSpotActive ?? BaseContent.BadTex;
            return new Command_Action
            {
                defaultLabel = "Tell " + (pawn?.LabelShort ?? "her") + "...",
                defaultDesc = "Type what you want " + (pawn?.LabelShort ?? "her") + " to do. She decides how, and answers you." +
                              (PlayerRequestActive() ? "\n\nCurrent request: " + playerRequest : ""),
                icon = tex,
                action = () => Find.WindowStack.Add(new Dialog_TellPawn(this))
            };
        }
    }

    public class Dialog_TellPawn : Window
    {
        readonly PawnBrain brain;
        string text = "";

        public override Vector2 InitialSize => new Vector2(560f, 230f);

        public Dialog_TellPawn(PawnBrain brain)
        {
            this.brain = brain;
            forcePause = true;
            doCloseX = true;
            absorbInputAroundWindow = true;
            closeOnClickedOutside = true;
        }

        public override void DoWindowContents(Rect inRect)
        {
            string who = brain.pawn?.LabelShort ?? "her";
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 34f), "Tell " + who);
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(0f, 38f, inRect.width, 24f), "What should " + who + " do? Any language. / อยากให้ทำอะไร พิมพ์ได้เลย");
            text = Widgets.TextField(new Rect(0f, 66f, inRect.width, 32f), text);
            if (brain.PlayerRequestActive())
                Widgets.Label(new Rect(0f, 104f, inRect.width, 44f), "Current request: " + brain.playerRequest);

            float y = inRect.height - 36f;
            if (brain.PlayerRequestActive() && Widgets.ButtonText(new Rect(0f, y, 170f, 34f), "Drop the request"))
            {
                brain.ClearPlayerRequest();
                Close();
            }
            if (Widgets.ButtonText(new Rect(inRect.width - 140f, y, 140f, 34f), "Send"))
                Send();
        }

        public override void OnAcceptKeyPressed() => Send(); // Enter sends

        void Send()
        {
            if (!string.IsNullOrWhiteSpace(text)) brain.PlayerSays(text);
            Close();
        }
    }
}
