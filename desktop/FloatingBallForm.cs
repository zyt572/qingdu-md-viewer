using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Qingdu.Desktop
{
    internal sealed class FloatingBallForm : Form
    {
        private readonly ToolTip _toolTip = new ToolTip();
        private bool _mouseDown;
        private bool _dragged;
        private Point _mouseDownCursor;
        private Point _mouseDownLocation;
        private string _tip = "清读 · 单击打开阅读器，右键更多";

        public event Action BallClicked;
        public event Action BallMoved;

        public FloatingBallForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Text = "清读悬浮球";
            ClientSize = new Size(58, 58);
            MinimumSize = MaximumSize = new Size(58, 58);
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.FromArgb(52, 126, 96);
            UpdateRegion();
        }

        public string BallTip
        {
            get { return _tip; }
            set
            {
                _tip = value ?? "清读";
                _toolTip.SetToolTip(this, _tip);
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ClassStyle |= NativeMethods.CsDropShadow;
                parameters.ExStyle |= NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate;
                return parameters;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            _toolTip.SetToolTip(this, _tip);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateRegion();
            Invalidate();
        }

        private void UpdateRegion()
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
                var old = Region;
                Region = new Region(path);
                if (old != null) old.Dispose();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

            var outer = new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            using (var ring = new SolidBrush(Color.FromArgb(228, 241, 232)))
            {
                graphics.FillEllipse(ring, outer);
            }

            var inner = new Rectangle(3, 3, ClientSize.Width - 7, ClientSize.Height - 7);
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(inner);
                using (var fill = new LinearGradientBrush(inner, Color.FromArgb(87, 165, 131), Color.FromArgb(35, 103, 78), 55f))
                {
                    graphics.FillPath(fill, path);
                }
                using (var rim = new Pen(Color.FromArgb(70, 255, 255, 255), 1f))
                {
                    graphics.DrawPath(rim, path);
                }
            }

            // Soft top-left sheen.
            using (var sheen = new SolidBrush(Color.FromArgb(18, 255, 255, 255)))
            {
                graphics.FillEllipse(sheen, 8, 6, 30, 18);
            }

            DrawBook(graphics, 0f, 0f, 1f);

            // A small warm spark ties the ball to the page's orange accent.
            using (var spark = new SolidBrush(Color.FromArgb(236, 176, 120)))
            {
                graphics.FillEllipse(spark, 41.2f, 13.8f, 5.8f, 5.8f);
            }
        }

        /// <summary>Draws the open-book mark in the 58 px ball's coordinate space.</summary>
        private static void DrawBook(Graphics graphics, float offsetX, float offsetY, float scale)
        {
            PointF P(float x, float y)
            {
                return new PointF(offsetX + x * scale, offsetY + y * scale);
            }

            using (var paper = new SolidBrush(Color.FromArgb(236, 255, 255, 252)))
            using (var white = new Pen(Color.FromArgb(250, 255, 255, 252), 1.65f * scale))
            using (var pageLine = new Pen(Color.FromArgb(98, 220, 241, 229), 0.85f * scale))
            {
                white.LineJoin = LineJoin.Round;
                white.StartCap = LineCap.Round;
                white.EndCap = LineCap.Round;
                pageLine.StartCap = LineCap.Round;
                pageLine.EndCap = LineCap.Round;

                var left = new[]
                {
                    P(14.2f, 20.8f), P(19.4f, 21.8f), P(25.1f, 24.4f), P(28.6f, 26.5f),
                    P(28.6f, 38.9f), P(24.8f, 35.9f), P(19.2f, 33.4f), P(14.2f, 32.4f)
                };
                var right = new[]
                {
                    P(42.8f, 20.8f), P(37.6f, 21.8f), P(31.9f, 24.4f), P(28.4f, 26.5f),
                    P(28.4f, 38.9f), P(32.2f, 35.9f), P(37.8f, 33.4f), P(42.8f, 32.4f)
                };
                graphics.FillPolygon(paper, left);
                graphics.FillPolygon(paper, right);
                graphics.DrawPolygon(white, left);
                graphics.DrawPolygon(white, right);
                graphics.DrawLine(white, P(28.5f, 26.2f), P(28.5f, 38.9f));

                graphics.DrawLine(pageLine, P(17.4f, 25.9f), P(24.0f, 28.4f));
                graphics.DrawLine(pageLine, P(17.4f, 29.2f), P(24.0f, 31.7f));
                graphics.DrawLine(pageLine, P(39.6f, 25.9f), P(33.0f, 28.4f));
                graphics.DrawLine(pageLine, P(39.6f, 29.2f), P(33.0f, 31.7f));
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _mouseDown = true;
            _dragged = false;
            _mouseDownCursor = Cursor.Position;
            _mouseDownLocation = Location;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_mouseDown) return;
            var cursor = Cursor.Position;
            var dx = cursor.X - _mouseDownCursor.X;
            var dy = cursor.Y - _mouseDownCursor.Y;
            if (!_dragged && Math.Abs(dx) + Math.Abs(dy) > 3) _dragged = true;
            if (_dragged)
            {
                Location = ClampToScreen(new Point(_mouseDownLocation.X + dx, _mouseDownLocation.Y + dy));
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !_mouseDown) return;
            _mouseDown = false;
            Capture = false;
            if (_dragged)
            {
                var handler = BallMoved;
                if (handler != null) handler();
            }
            else
            {
                var handler = BallClicked;
                if (handler != null) handler();
            }
        }

        public Point ClampToScreen(Point location)
        {
            var area = SystemInformation.VirtualScreen;
            var x = Math.Max(area.Left, Math.Min(location.X, area.Right - Width));
            var y = Math.Max(area.Top, Math.Min(location.Y, area.Bottom - Height));
            return new Point(x, y);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _toolTip.Dispose();
            base.Dispose(disposing);
        }
    }
}
