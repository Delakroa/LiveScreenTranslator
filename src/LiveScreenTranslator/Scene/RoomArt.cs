using System.Windows;
using System.Windows.Media;

namespace LiveScreenTranslator.Scene;

internal sealed class RoomArt : FrameworkElement
{
    private bool open;
    private bool near = true;
    private DrawingGroup? painting;

    internal void SetView(bool doorOpen, bool isNear)
    {
        if (open != doorOpen)
        {
            painting = null;
        }

        open = doorOpen;
        near = isNear;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (ActualHeight <= 0 || ActualWidth <= 0)
        {
            return;
        }

        // Начало координат рисунка — середина верхнего края. Запас по бокам
        // и за потолком позволяет отойти от двери без растяжения кладки.
        painting ??= Painter.Paint(open);
        double scale = ActualHeight / 720 * (near ? 1 : 0.69);
        var viewport = new Rect(RenderSize);
        drawingContext.DrawRectangle(Brushes.Black, null, viewport);
        drawingContext.PushClip(new RectangleGeometry(viewport));
        drawingContext.PushTransform(new TranslateTransform(ActualWidth / 2, ActualHeight * 0.47));
        drawingContext.PushTransform(new ScaleTransform(scale, scale));
        drawingContext.PushTransform(new TranslateTransform(0, -338));
        drawingContext.DrawDrawing(painting);
        drawingContext.Pop();
        drawingContext.Pop();
        drawingContext.Pop();
        drawingContext.Pop();
    }

    private sealed class Painter(DrawingContext dc)
    {
        private readonly Random random = new(743);
        private static readonly Geometry Opening = Geometry.Parse(
            "M-164,608 L-164,232 A164,164 0 0 1 164,232 L164,608 Z");

        internal static DrawingGroup Paint(bool doorOpen)
        {
            var group = new DrawingGroup();
            using (var context = group.Open())
            {
                new Painter(context).Room(doorOpen);
            }

            group.Freeze();
            return group;
        }

        private static Color ColorOf(uint argb) => Color.FromArgb(
            argb < 0x1000000 ? (byte)255 : (byte)(argb >> 24),
            (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

        private static SolidColorBrush Ink(uint color) => new(ColorOf(color));

        private static LinearGradientBrush Wash(uint top, uint bottom, double angle = 90) =>
            new(ColorOf(top), ColorOf(bottom), angle);

        private void Box(Brush brush, double x, double y, double w, double h) =>
            dc.DrawRectangle(brush, null, new Rect(x, y, w, h));

        private void Oval(uint color, double x, double y, double rx, double ry) =>
            dc.DrawEllipse(Ink(color), null, new Point(x, y), rx, ry);

        private void Glow(uint color, double x, double y, double rx, double ry)
        {
            Color c = ColorOf(color);
            var brush = new RadialGradientBrush(c, Color.FromArgb(0, c.R, c.G, c.B));
            dc.DrawEllipse(brush, null, new Point(x, y), rx, ry);
        }

        private void Line(uint color, double width, double x, double y, double x2, double y2) =>
            dc.DrawLine(new Pen(Ink(color), width), new Point(x, y), new Point(x2, y2));

        private void Shape(Brush brush, params double[] points)
        {
            var geometry = new StreamGeometry();
            using (var path = geometry.Open())
            {
                path.BeginFigure(new Point(points[0], points[1]), true, true);
                for (int i = 2; i < points.Length; i += 2)
                {
                    path.LineTo(new Point(points[i], points[i + 1]), true, false);
                }
            }

            dc.DrawGeometry(brush, null, geometry);
        }

        private void Room(bool doorOpen)
        {
            Box(Ink(0x0B1920), -1340, -250, 2680, 1300);
            Wall();
            Floor(doorOpen);
            Glow(0xC405101A, 0, 358, 344, 600);
            foreach (int side in new[] { -1, 1 })
            {
                dc.PushTransform(new ScaleTransform(side, 1));
                Pillar();
                Glow(0xA1FFA648, 317, 293, 213, 287);
                Glow(0x55B95327, 318, 376, 250, 304);
                dc.Pop();
            }

            var surround = Geometry.Parse("M-224,608 V232 A224,224 0 0 1 224,232 V608 Z");
            dc.DrawGeometry(Ink(0x0A161D), new Pen(Ink(0x8509161B), 18), surround);
            dc.PushClip(Opening);
            if (doorOpen)
            {
                Landscape();
            }
            else
            {
                OakDoor();
            }

            dc.Pop();
            Arch();
            foreach (int side in new[] { -1, 1 })
            {
                dc.PushTransform(new ScaleTransform(side, 1));
                Lantern();
                dc.Pop();
            }

            Shape(Wash(0x55646B, 0x1B292D), -187, 602, 187, 602, 209, 618, -209, 618);
            Box(Ink(0x111C24), -209, 618, 418, 8);
            Line(doorOpen ? 0xAADFFFF7u : 0x888C9DA5u, 2, -205, 618, 205, 618);
            Glow(doorOpen ? 0xA982EEE9u : 0x705DDCD8u, 0, 603, 185, doorOpen ? 55 : 10);
            for (int i = 0; i < 69; i++)
            {
                double r = random.NextDouble() * 1.8 + 0.45;
                Oval(0x9EFFD393, random.Next(-475, 475), random.Next(60, 597), r, r);
            }

            var edge = new RadialGradientBrush();
            edge.GradientStops.Add(new GradientStop(Colors.Transparent, 0.22));
            edge.GradientStops.Add(new GradientStop(ColorOf(0x9E020B12), 0.68));
            edge.GradientStops.Add(new GradientStop(ColorOf(0xED010912), 1));
            Box(edge, -1330, -300, 2660, 1300);
        }

        private void Wall()
        {
            uint[] stone = [0x385865, 0x335463, 0x446471, 0x324E5C, 0x3B606B];
            for (int row = 0; row < 12; row++)
            {
                double y = 521 - row * 70;
                for (double x = -1370 - row % 2 * 75; x < 1330;)
                {
                    double w = random.Next(110, 183);
                    double cut = random.Next(4, 15);
                    var face = Wash(stone[random.Next(stone.Length)], 0x193240, 78);
                    Shape(face, x + cut, y, x + w - 9, y, x + w - 3, y + 6,
                        x + w - 4, y + 59, x + w - cut, y + 66, x + 7, y + 65, x, y + 58, x, y + cut);
                    Line(0x4779B9BC, 2, x + cut, y + 2, x + w - 13, y + 2);
                    Shape(Ink(0x27051121), x, y + 56, x + 15, y + 62, x + w - 4, y + 54,
                        x + w - cut, y + 65, x + 8, y + 65);
                    double chip = x + w * random.NextDouble() * 0.68 + 12;
                    Shape(Ink(0x3011282D), chip, y, chip + 12, y, chip + 7, y + 7,
                        chip + 13, y + 17, chip + 4, y + 9);
                    x += w;
                }
            }

            Box(Wash(0xAD081C29, 0x12233643), -1330, -175, 2660, 423);
            Box(Wash(0x47071826, 0xDA071421), -1330, 372, 2660, 228);
            Box(Wash(0x405867, 0x121E28), -1330, 562, 2660, 38);
        }

        private void Pillar()
        {
            Box(Ink(0x89071620), 394, -250, 139, 858);
            for (int i = 0; i < 8; i++)
            {
                double y = 448 - 99 * i;
                Box(Wash(0x304854, 0x132331, 4), 406, y, 101, 96);
                Box(Wash(0x586F71, 0x344D56), 406, y, 12, 96);
                Line(0x5987B4B1, 2, 419, y + 2, 497, y + 2);
            }

            Box(Wash(0x586D71, 0x142932, 12), 393, 530, 126, 16);
            Box(Wash(0x3F5960, 0x10232F, 4), 389, 548, 136, 55);
            Shape(Wash(0x354A4F, 0x111923, 7), 389, 595, 525, 595, 543, 616, 373, 616);
            Box(Ink(0x0F1D27), 373, 616, 170, 12);
            // Лоза по краю колонны.
            for (int i = 0; i < 17; i++)
            {
                double y = 20 * i - 68;
                double x = 393 + 19 * Math.Sin(i * 0.5);
                Line(0x132E30, 3, x, y, 393 + 19 * Math.Sin((i + 1) * 0.5), y + 20);
                int s = i % 2 == 0 ? 1 : -1;
                Shape(Wash(0x42796D, 0x112A2C), x, y, x + s * 17, y + 3,
                    x + s * 28, y + 28, x + s * 9, y + 22);
            }
        }

        private void Floor(bool doorOpen)
        {
            Box(Wash(0x0B1720, 0x35505B), -1340, 600, 2680, 390);
            double[] rows = [602, 626, 665, 726, 822, 980];
            for (int i = 0; i < rows.Length - 1; i++)
            {
                double y = rows[i], next = rows[i + 1] - 3;
                double spread = (next - 425) / (y - 425);
                double w = (y - 425) * 0.68;
                for (double x = -(Math.Ceiling(1340 / w) + 0.5 * (i % 2)) * w; x < 1340; x += w)
                {
                    Shape(Wash(0x395661, 0x172D3A), x, y, x + w - 3, y,
                        (x + w - 3) * spread, next, x * spread, next);
                    Line(0x556E9398, 1.5, x + 5, y, x + w - 6, y);
                }
            }

            Glow(0x8555C6CC, 0, 637, 298, 96);
            foreach (int side in new[] { -1, 1 })
            {
                Glow(0x7FFC9939, side * 331, 620, 138, 64);
            }

            if (doorOpen)
            {
                Shape(Wash(0x8570F4EF, 0x076AE0FF), -159, 605, 159, 605, 376, 912, -376, 912);
            }
        }

        private void Arch()
        {
            dc.DrawGeometry(null, new Pen(Ink(0x5707090C), 12), Opening);
            for (int i = 0; i < 15; i++)
            {
                dc.PushTransform(new RotateTransform((i - 7) * 12, 0, 232));
                double top = i == 7 ? -1 : 9 + i % 3;
                Shape(Wash(i % 2 == 0 ? 0x739299u : 0x587888u, 0x283F4C, 107),
                    -21, top, 21, top, 16, 62, -16, 62);
                Shape(Ink(0x172932), -16, 62, 16, 62, 13, 69, -13, 69);
                Line(0x9CC2D4CC, 2, -18, top + 2, 18, top + 2);
                Line(0x6EABBDC0, 2, -20, top + 3, -15, 58);
                dc.Pop();
            }

            Shape(Ink(0x1E3440), -13, 29, 0, 9, 13, 29, 0, 53);
            Shape(Wash(0xC3FCED, 0x31968E), -8, 29, 0, 17, 8, 29, 0, 44);
            Glow(0x8362F3DE, 0, 31, 34, 36);
            for (int side = -1; side <= 1; side += 2)
            {
                dc.PushTransform(new ScaleTransform(side, 1));
                for (int i = 0; i < 5; i++)
                {
                    double y = 235 + 66 * i;
                    Box(Wash(0x496371, 0x263E4B, 11), 168, y, 54, 63);
                    Box(Ink(0x102634), 162, y, 9, 63);
                    Line(0x759EC4C6, 2, 173, y + 2, 219, y + 2);
                    Line(0x50F4DA9A, 2, 220, y + 3, 220, y + 56);
                }

                Box(Wash(0x789699, 0x324D55), 156, 222, 77, 18);
                Box(Wash(0x566C74, 0x162B35), 156, 556, 77, 47);
                Line(0x7187A4A4, 3, 161, 566, 230, 566);
                Glow(0x8EFFAB51, 238, 289, 74, 207);
                dc.Pop();
            }
        }

        private void OakDoor()
        {
            Box(Ink(0x21161B), -170, 60, 340, 550);
            uint[] planks = [0x71412C, 0x815038, 0x834A30, 0x623423, 0x74432B, 0x874F31, 0x73432D, 0x61392B];
            for (int i = 0; i < planks.Length; i++)
            {
                double x = i * 41 - 164;
                Box(Wash(planks[i], 0x352021, 86), x + 2, 62, 38, 541);
                Line(0xA4E38E4C, 2, x + 3, 105, x + 3, 598);
                for (int j = 0; j < 17; j++)
                {
                    double a = x + random.Next(6, 36), y = random.Next(92, 586);
                    Shape(Ink(j % 3 == 0 ? 0x3EEB9857u : 0x451E0C0Eu),
                        a, y, a + 1, y + 24, a - 2, y + random.Next(39, 130));
                }
            }

            Glow(0x9CD47931, 0, 287, 207, 238);
            for (int i = 0; i < 2; i++)
            {
                double y = 260 + 211 * i;
                Shape(Wash(0x344047, 0x12191B), -166, y, 34, y, 55, y + 13, 34, y + 26, -166, y + 26);
                Line(0xA88955, 2, -162, y + 1, 34, y + 1);
                Line(0x6A120F15, 5, -164, y + 28, 33, y + 28);
                for (int j = 0; j < 5; j++)
                {
                    Rivet(-139 + 40 * j, y + 13);
                }
            }

            // Медная розетка в форме восьмилучевой звезды.
            Oval(0x331A17, 0, 183, 54, 54);
            Oval(0xBC7A40, 0, 180, 51, 51);
            Oval(0x1A2F34, 0, 180, 47, 47);
            for (int i = 0; i < 8; i++)
            {
                dc.PushTransform(new RotateTransform(45 * i, 0, 180));
                double tip = i % 2 == 0 ? 124 : 143;
                Shape(Ink(0xF5C77C), -9, 166, 0, tip, 0, 177);
                Shape(Ink(0xA85B30), 0, 177, 0, tip, 9, 166);
                dc.Pop();
            }

            Oval(0xDB9854, 0, 180, 17, 17);
            Oval(0x173A3E, 0, 180, 13, 13);
            Shape(Wash(0xC8FDEA, 0x1A928B), 0, 169, 7, 180, 0, 191, -7, 180);
            Glow(0x5D5BEBD1, 0, 180, 40, 40);
            Shape(Wash(0x63422C, 0x121718), 90, 316, 122, 351, 90, 406, 58, 351);
            Oval(0x26181A, 90, 358, 24, 25);
            dc.DrawEllipse(null, new Pen(Wash(0xFCDA95, 0x8C4721), 7), new Point(90, 362), 21, 23);
            Rivet(90, 340);
            Glow(0x8E0B121C, 0, 604, 207, 140);
        }

        private void Rivet(double x, double y)
        {
            Oval(0x161419, x, y + 2, 6, 6);
            Oval(0xBC783F, x, y, 5, 5);
            Oval(0xFBD08D, x - 1, y - 2, 3, 2);
        }

        private void Lantern()
        {
            const double x = 313;
            Glow(0xB2FA8F2B, x, 286, 128, 155);
            Box(Ink(0x152328), 306, 163, 14, 215);
            Shape(Wash(0x19262D, 0x462B20), 296, 150, 330, 150, 338, 172, x, 210, 288, 172);
            Rivet(x, 165);
            for (int i = 0; i < 5; i++)
            {
                dc.DrawEllipse(null, new Pen(Ink(0x352521), 4), new Point(x, 181 + 11 * i), 5, 8);
            }

            Shape(Wash(0x271A16, 0x9B4F23), 273, 247, 353, 247, 341, 335, 285, 335);
            Shape(Wash(0xF57D23, 0xFFFBA5), 280, 254, 346, 254, 335, 324, 291, 324);
            Glow(0xFFFFDC5D, x, 292, 55, 65);
            Shape(Ink(0xFFFAD1), 302, 307, 303, 292, 310, 298, 311, 275, 318, 262,
                316, 283, 324, 297, 324, 313, 315, 319, 308, 318);
            Line(0x6B3920, 4, 294, 250, 300, 329);
            Line(0x6B3920, 4, 332, 250, 326, 329);
            Shape(Wash(0x292125, 0xA35525), x, 214, 337, 237, 357, 245, 357, 253, 269, 253, 269, 245, 289, 237);
            Line(0xFFBD63, 2, 270, 252, 356, 252);
            Shape(Wash(0xBA6028, 0x201A1B), 279, 325, 347, 325, 344, 336, x, 353, 282, 336);
            Line(0xFFCA72, 2, 281, 326, 345, 326);
            Rivet(x, 351);
            Glow(0x71FFC943, x, 289, 79, 91);
            Glow(0x45FFBE40, x, 290, 153, 165);
        }

        private void Landscape()
        {
            Box(Wash(0x12335A, 0x88E3E4), -170, 62, 340, 342);
            for (int i = 0; i < 76; i++)
            {
                double r = random.NextDouble() * 1.65;
                Oval(0xC5F6FDF0, random.Next(-163, 163), random.Next(70, 281), r, r);
            }

            Glow(0xA19CFFFD, 22, 185, 157, 157);
            Glow(0xBBDAFFF6, 22, 185, 85, 85);
            Oval(0xFDFFE4, 22, 185, 43, 43);
            Shape(Ink(0x8FD5F6EE), -90, 215, 8, 208, 43, 200, 80, 207, 132, 211, 50, 215);
            Shape(Wash(0x326284, 0x7DC2CC), -170, 265, -106, 197, -24, 279, 28, 248,
                54, 268, 103, 210, 170, 284, 170, 404, -170, 404);
            Shape(Ink(0xB2E2E4), -106, 197, -24, 279, -85, 243, -80, 262, -113, 226, -136, 231);
            Shape(Ink(0xCAEDE8), 103, 210, 158, 271, 111, 240, 89, 251, 95, 237, 66, 256);
            Shape(Wash(0x245772, 0x428498), -170, 291, -128, 258, -86, 317, -53, 296, 3, 363,
                69, 301, 94, 307, 170, 265, 170, 408, -170, 408);
            Box(Wash(0x89E2D9, 0x235578), -170, 387, 340, 222);
            for (int i = 0; i < 68; i++)
            {
                double y = random.Next(388, 540), x = random.Next(-92, 105);
                Line(0x92CEFDF0, 1.7, x, y, x + random.Next(8, 59), y);
            }

            Shape(Ink(0x153D50), -170, 317, -105, 336, -64, 330, -36, 383, 7, 401, -170, 412);
            foreach (int side in new[] { -1, 1 })
            {
                dc.PushTransform(new ScaleTransform(side, 1));
                double drop = side > 0 ? 0 : 47;
                Shape(Wash(0x215967, 0x102937), 164, 383 + drop, 46, 439 + drop,
                    7, 443 + drop, 164, 462 + drop);
                for (int i = 0; i < 8; i++)
                {
                    double x = 48 + i * 17;
                    Pine(x, 437 + drop - i * 3, random.Next(34, 72) + i * 10);
                }

                Shape(Ink(0x0B2433), 164, 460 + drop, 0, 564, 0, 608, 164, 608);
                Pine(138, 530 + drop, 253 - drop);
                Pine(90, 548, 110 + drop);
                dc.Pop();
            }

            Shape(Wash(0x83BAB7, 0x486873), -15, 535, 22, 535, 135, 610, -140, 610);
            Line(0x1C414F, 3, -64, 567, 70, 567);
            Line(0x1C414F, 4, -102, 590, 109, 590);
            // Видимая кромка открытой внутрь створки.
            Shape(Wash(0x20141B, 0x593224, 0), -169, 98, -115, 150, -115, 545, -169, 612);
            Line(0xFFC381, 3, -115, 151, -115, 545);
            Line(0x130F13, 4, -144, 130, -144, 579);
            Rivet(-124, 344);
        }

        private void Pine(double x, double y, double height)
        {
            var branches = Wash(0x10384A, 0x091D2B);
            for (int i = 0; i < 4; i++)
            {
                double top = y - height + i * height * 0.19;
                double w = height * (0.084 + i * 0.04);
                Shape(branches, x, top, x + w, top + height * 0.44, x, top + height * 0.38, x - w, top + height * 0.44);
            }
        }
    }
}
