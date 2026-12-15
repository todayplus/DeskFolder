using System;
using System.Drawing;
using System.Windows.Forms;

namespace DeskFolder
{
    internal static class Dialogs
    {
        public const string AppTitle = "바탕화면 폴더";

        // 입력 칸 여러 개짜리 간단한 입력 창. 취소하면 null.
        public static string[] Prompt(IWin32Window owner, string title, string[] labels, string[] values, float s)
        {
            using (Form f = new Form())
            {
                f.Text = title;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MinimizeBox = false; f.MaximizeBox = false;
                f.ShowInTaskbar = false;
                f.StartPosition = FormStartPosition.CenterScreen;
                f.TopMost = true;
                f.Font = new Font(Painter.FontName, 9.5f);
                int pad = (int)(14 * s), w = (int)(340 * s), y = pad;
                TextBox[] boxes = new TextBox[labels.Length];
                for (int i = 0; i < labels.Length; i++)
                {
                    Label lb = new Label();
                    lb.Text = labels[i];
                    lb.AutoSize = true;
                    lb.Location = new Point(pad, y);
                    f.Controls.Add(lb);
                    y += (int)(22 * s);
                    TextBox tb = new TextBox();
                    tb.Text = values != null && i < values.Length ? values[i] : "";
                    tb.Location = new Point(pad, y);
                    tb.Width = w;
                    f.Controls.Add(tb);
                    boxes[i] = tb;
                    y += tb.Height + (int)(12 * s);
                }
                Button ok = new Button();
                ok.Text = "확인";
                ok.DialogResult = DialogResult.OK;
                ok.Size = new Size((int)(84 * s), (int)(30 * s));
                Button cancel = new Button();
                cancel.Text = "취소";
                cancel.DialogResult = DialogResult.Cancel;
                cancel.Size = ok.Size;
                cancel.Location = new Point(pad + w - cancel.Width, y);
                ok.Location = new Point(cancel.Left - ok.Width - (int)(8 * s), y);
                f.Controls.Add(ok); f.Controls.Add(cancel);
                f.AcceptButton = ok; f.CancelButton = cancel;
                f.ClientSize = new Size(w + 2 * pad, y + ok.Height + pad);
                f.Shown += delegate { boxes[0].Focus(); boxes[0].SelectAll(); };
                if (f.ShowDialog(owner) != DialogResult.OK) return null;
                string[] res = new string[boxes.Length];
                for (int i = 0; i < boxes.Length; i++) res[i] = boxes[i].Text;
                return res;
            }
        }

        public static string PromptOne(IWin32Window owner, string title, string label, string value, float s)
        {
            string[] r = Prompt(owner, title, new string[] { label }, new string[] { value }, s);
            if (r == null) return null;
            string v = r[0].Trim();
            return v.Length == 0 ? null : v;
        }

        public static void Info(IWin32Window owner, string msg)
        {
            MessageBox.Show(owner, msg, AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public static bool Confirm(IWin32Window owner, string msg)
        {
            return MessageBox.Show(owner, msg, AppTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        }
    }
}
