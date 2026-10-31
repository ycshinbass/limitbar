// 상세창의 배치와 표시.
// 값/막대/초기화 시각을 서로 다른 행에 배치해 DPI 변경 시 겹침을 줄입니다.
// 닫기/포커스 이탈은 창 숨김이며 트레이 종료와 다릅니다.

using System;
using System.Drawing;
using System.Windows.Forms;

namespace LimitBar
{
    internal sealed class Popup : Form
    {
        private readonly TableLayoutPanel grid;
        private readonly Label[] values = new Label[2], resets = new Label[2];
        private readonly Panel[] bars = new Panel[2];
        private readonly Label account, status;
        private readonly Button login, refresh;
        private Snapshot usage;
        private bool stale;
        internal event EventHandler LoginRequested, RefreshRequested;

        internal Popup()
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            Text = "LimitBar · ChatGPT 사용량"; Font = new Font("Malgun Gothic", 10);
            Icon = Program.AppIcon(); BackColor = Color.FromArgb(24, 30, 40); ForeColor = Color.FromArgb(235, 241, 248);
            FormBorderStyle = FormBorderStyle.FixedToolWindow; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(364, 380);
            grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), Margin = Padding.Empty, ColumnCount = 2, RowCount = 15 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 66)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
            foreach (int height in new[] { 36, 24, 6, 28, 10, 24, 12, 28, 10, 24, 10, 24, 38, 32, 28 }) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            var title = Label("LimitBar", 18); title.Font = new Font("Segoe UI", 18, FontStyle.Bold); Add(title, 0, 0, 2);
            var subtitle = Label("ChatGPT 사용량 트레이", 9); subtitle.ForeColor = Muted; Add(subtitle, 1, 0, 2);
            for (int i = 0; i < 2; i++)
            {
                int row = i, y = i == 0 ? 3 : 7;
                Add(Label(i == 0 ? "5시간 한도" : "주간 한도", 10), y, 0, 1);
                values[i] = Label("확인 불가", 13); values[i].Font = new Font("Malgun Gothic", 13, FontStyle.Bold); values[i].TextAlign = ContentAlignment.MiddleRight; Add(values[i], y, 1, 1);
                bars[i] = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.FromArgb(55, 64, 80) };
                bars[i].Paint += delegate(object sender, PaintEventArgs e)
                {
                    var q = usage == null ? null : row == 0 ? usage.FiveHour : usage.Weekly;
                    if (q != null) using (var fill = new SolidBrush(IconRenderer.ColorFor(q, stale))) e.Graphics.FillRectangle(fill, 0, 0, (float)(bars[row].Width * q.Remaining / 100), bars[row].Height);
                };
                Add(bars[i], y + 1, 0, 2);
                resets[i] = Label("초기화 시각 확인 불가", 9); resets[i].ForeColor = Muted; Add(resets[i], y + 2, 0, 2);
            }
            account = Label("로그인 상태 확인 중", 9); account.ForeColor = Muted; Add(account, 11, 0, 2);
            status = Label("연결 준비 중", 8.5f); Add(status, 12, 0, 2);
            login = Button("ChatGPT 로그인"); login.BackColor = Color.FromArgb(34, 91, 76); login.Margin = new Padding(0, 0, 8, 0); Add(login, 13, 0, 1);
            refresh = Button("새로고침"); Add(refresh, 13, 1, 1);
            var hint = Label("숫자: 5시간 / 위 막대: 5시간 / 아래 막대: 주간", 8); hint.ForeColor = Muted; Add(hint, 14, 0, 2);
            login.Click += delegate { var h = LoginRequested; if (h != null) h(this, EventArgs.Empty); };
            refresh.Click += delegate { var h = RefreshRequested; if (h != null) h(this, EventArgs.Empty); };
            Controls.Add(grid);
            Deactivate += delegate { Hide(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e) { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
            ResumeLayout(false);
        }
        private static Color Muted { get { return Color.FromArgb(161, 174, 193); } }
        private static Label Label(string text, float size) { return new Label { Text = text, Dock = DockStyle.Fill, Margin = Padding.Empty, AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Malgun Gothic", size) }; }
        private static Button Button(string text) { return new Button { Text = text, Dock = DockStyle.Fill, Margin = Padding.Empty, FlatStyle = FlatStyle.Flat, Font = new Font("Malgun Gothic", 9), BackColor = Color.FromArgb(43, 54, 69) }; }
        private void Add(Control control, int row, int column, int span) { grid.Controls.Add(control, column, row); if (span > 1) grid.SetColumnSpan(control, span); }
        // 표시 전용 메서드입니다. 서버 조회/인증은 요청 이벤트를 받은 상위 앱에서 처리합니다.
        internal void UpdateData(Snapshot snapshot, bool old, string message, string accountText, bool authenticated, bool busy)
        {
            usage = snapshot; stale = old;
            var quotas = new[] { usage == null ? null : usage.FiveHour, usage == null ? null : usage.Weekly };
            for (int i = 0; i < 2; i++)
            {
                var q = quotas[i]; values[i].Text = IconRenderer.Percent(q); values[i].ForeColor = IconRenderer.ColorFor(q, stale);
                resets[i].Text = q == null || !q.ResetsAt.HasValue ? "초기화 시각 확인 불가" : q.ResetsAt.Value <= Snapshot.Now ? "초기화 시각 경과 · 서버 확인 필요" : "초기화 " + DateTimeOffset.FromUnixTimeSeconds(q.ResetsAt.Value).LocalDateTime.ToString("M월 d일 (ddd) HH:mm");
                bars[i].Invalidate();
            }
            string last = usage == null ? "아직 조회된 값 없음" : "마지막 확인 " + DateTimeOffset.FromUnixTimeSeconds(usage.FetchedAt).LocalDateTime.ToString("M/d HH:mm:ss");
            status.Text = !String.IsNullOrEmpty(message) ? message + (usage == null ? "" : "\n" + last) : "3분마다 갱신 · " + last;
            status.ForeColor = stale ? Color.FromArgb(255, 191, 70) : Muted;
            account.Text = accountText; login.Text = authenticated ? "ChatGPT 계정 변경" : "ChatGPT 로그인";
            login.Enabled = !busy; refresh.Enabled = !busy; refresh.Text = busy ? "확인 중…" : "새로고침";
        }
        // 현재 커서가 있는 화면의 작업 영역을 기준으로 표시하여 다중 모니터에서 창이 화면 밖으로 나가지 않게 합니다.
        internal void OpenNearTaskbar()
        {
            Show(); var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(Math.Max(area.Left, area.Right - Width - 12), Math.Max(area.Top, area.Bottom - Height - 12)); Activate();
        }
        internal void AssertLayout()
        {
            grid.PerformLayout();
            foreach (var bar in bars)
            {
                if (bar.Width < grid.ClientSize.Width - grid.Padding.Horizontal - 8) throw new Exception("Usage bar does not fill its row.");
                foreach (Control control in grid.Controls) if (control is Label && control.Bounds.IntersectsWith(bar.Bounds)) throw new Exception("Popup label covers a usage bar.");
            }
        }
    }
}
