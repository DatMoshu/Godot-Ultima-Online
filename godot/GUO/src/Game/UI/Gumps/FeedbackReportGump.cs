// SPDX-License-Identifier: BSD-2-Clause
// PORT DEVIATION (GUO): ADR-0061 feedback report gump. Upstream has none; it
// opens only with Profile.FeedbackReports on (Ctrl+PrintScreen or -report).
using GUO.Game.Managers;
using GUO.Game.UI.Controls;
using GUO.UI.Feedback;
using GUO.Utility.Logging;

namespace GUO.Game.UI.Gumps
{
    /// <summary>
    /// Notes box and category for a captured frame. The frame and the game
    /// state were taken before this gump opened, so it never appears in its
    /// own screenshot. Built from stock UO gump art.
    /// </summary>
    internal sealed class FeedbackReportGump : Gump
    {
        private const int W = 360;
        private const int H = 300;
        private const int SaveId = 1, CancelId = 2;

        private readonly FeedbackReport _report;
        private readonly StbTextBox _notes;
        private readonly RadioButton[] _categories = new RadioButton[FeedbackReport.Categories.Length];
        private readonly Label _status;

        public FeedbackReportGump(World world, FeedbackReport report) : base(world, 0, 0)
        {
            _report = report;
            CanMove = true;
            CanCloseWithRightClick = true;
            AcceptMouseInput = true;
            Width = W; Height = H;
            X = System.Math.Max(0, (Client.Game.Window.ClientBounds.Width - W) / 2);
            Y = System.Math.Max(0, (Client.Game.Window.ClientBounds.Height - H) / 3);

            Add(new ResizePic(0x0A28) { Width = W, Height = H });
            Add(new Label("Report", true, 0x0481, font: 1) { X = 24, Y = 18 });
            Add(new Label(report.Frame != null ? "Frame captured. Add a note:" : "No frame captured. Add a note:",
                true, 0x0481, W - 48, 1) { X = 24, Y = 42 });

            Add(new ResizePic(0x0BB8) { X = 22, Y = 64, Width = W - 44, Height = 120 });
            _notes = new StbTextBox(1, 2000, W - 56, true, hue: 0x0000)
            {
                X = 28, Y = 68, Width = W - 56, Height = 112, Multiline = true
            };
            Add(_notes);

            int x = 24;
            for (int i = 0; i < _categories.Length; i++)
            {
                string name = FeedbackReport.Categories[i];
                _categories[i] = new RadioButton(0, 0x00D0, 0x00D1, char.ToUpperInvariant(name[0]) + name[1..], 1, 0x0481)
                {
                    X = x, Y = 196, IsChecked = name == report.Category
                };
                Add(_categories[i]);
                x += 100;
            }

            Add(new Button(SaveId, 0x0FA5, 0x0FA7, 0x0FA6) { X = 24, Y = 236, ButtonAction = ButtonAction.Activate });
            Add(new Label("Save report", true, 0x0481, font: 1) { X = 58, Y = 238 });
            Add(new Button(CancelId, 0x0FB1, 0x0FB3, 0x0FB2) { X = 200, Y = 236, ButtonAction = ButtonAction.Activate });
            Add(new Label("Discard", true, 0x0481, font: 1) { X = 234, Y = 238 });
            _status = new Label("", true, 0x0481, W - 48, 1) { X = 24, Y = 270 };
            Add(_status);

            _notes.SetKeyboardFocus();
        }

        internal string Notes { get => _notes.Text; set => _notes.SetText(value ?? ""); }

        internal string Category
        {
            get
            {
                for (int i = 0; i < _categories.Length; i++)
                    if (_categories[i].IsChecked) return FeedbackReport.Categories[i];
                return "bug";
            }
            set
            {
                for (int i = 0; i < _categories.Length; i++) _categories[i].IsChecked = FeedbackReport.Categories[i] == value;
            }
        }

        /// <summary>Saves and closes; returns the folder, or null after printing why it failed.</summary>
        internal string Save()
        {
            _report.Notes = _notes.Text ?? "";
            _report.Category = Category;
            try
            {
                string folder = _report.Save();
                GameActions.Print(World, "Report saved: " + folder, 0x44, Data.MessageType.System);
                Dispose();
                return folder;
            }
            catch (System.Exception ex)
            {
                _status.Text = "Could not save: " + ex.Message;
                Log.Error("feedback report: " + ex);
                return null;
            }
        }

        public override void OnButtonClick(int buttonID)
        {
            switch (buttonID)
            {
                case SaveId: Save(); break;
                case CancelId: Dispose(); break;
            }
        }
    }
}
