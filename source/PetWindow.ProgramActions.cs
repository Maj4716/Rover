using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace RoverPet
{
    internal sealed partial class PetWindow
    {
        private readonly Timer programTimer = new Timer { Interval = 700 };
        private readonly ProgramOpenWatcher programWatcher = new ProgramOpenWatcher();
        private readonly Queue<string> programRequests = new Queue<string>();

        internal void ShowProgramActions()
        {
            if (IsDisposed || IsExiting || IsSettingsOpen)
                return;
            IsSettingsOpen = true;
            RefreshKeyboardRegistration();
            try
            {
                menu.Close();
                using (var dialog = new ProgramActionsDialog(Options.ProgramActionRules, art.Icon,
                    Screen.FromPoint(Cursor.Position).WorkingArea, SaveProgramActions))
                    dialog.ShowDialog(this);
            }
            finally
            {
                IsSettingsOpen = false;
                RefreshKeyboardRegistration();
            }
        }

        private bool SaveProgramActions(ProgramActionRule[] rules)
        {
            ProgramActionRule[] before = Options.ProgramActionRules;
            Options.ProgramActionRules = rules;
            if (!Options.Save())
            {
                Options.ProgramActionRules = before;
                return false;
            }
            programRequests.Clear();
            ResetProgramWatcher();
            return true;
        }

        private void ResetProgramWatcher()
        {
            programWatcher.Reset(Options.ProgramActionRules);
            programTimer.Enabled = !IsExiting && Options.ProgramActionRules.Length != 0;
        }

        private void PollProgramActions()
        {
            if (IsExiting)
                return;
            foreach (ProgramActionRule rule in programWatcher.Poll())
                foreach (string action in rule.Actions)
                    programRequests.Enqueue(action);

            if (programRequests.Count > 0 && !IsSettingsOpen && !menu.Visible && (!Visible || IsLeaving))
                ShowPet();
        }

        private bool RunProgramAction(long now)
        {
            if (programRequests.Count == 0 || IsExiting || IsSettingsOpen || menu.Visible || held)
                return false;
            if (IsNapping || (IsResting && programRequests.Peek() != "Settle"))
                StartWake(now);
            else
            {
                Touch(now);
                StartAction(programRequests.Dequeue(), null, now);
            }
            return true;
        }
    }
}
