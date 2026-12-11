// VeriArc のアイコンを描いて .ico / .png に書き出す。
//   VeriArc.ico      アプリのアイコン: 青緑の角丸タイルに、ファスナーで閉じた箱と「検証済み」の緑のチェック
//   VeriArcFile.ico  関連付けたアーカイブのアイコン: ファスナー付きの書類に VeriArc の小さなバッジ
// 小さいサイズ (32px 以下) では、つぶれないよう細部を省いた専用の絵を描く。
// 使い方: dotnet run --project tools\IconGen -- <出力フォルダ>
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

string outDir = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "out");
Directory.CreateDirectory(outDir);
int[] sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];

var t = new Thread(() =>
{
    WriteIco(Path.Combine(outDir, "VeriArc.ico"), sizes, DrawApp);
    WriteIco(Path.Combine(outDir, "VeriArcFile.ico"), sizes, DrawFile);
    WritePng(Path.Combine(outDir, "VeriArc.png"), 512, DrawApp);
    WritePng(Path.Combine(outDir, "VeriArcFile.png"), 512, DrawFile);
    // 小さいサイズの確認用 (拡大して並べる)
    WritePreview(Path.Combine(outDir, "preview.png"));
});
t.SetApartmentState(ApartmentState.STA);
t.Start();
t.Join();
Console.WriteLine($"written to {outDir}");

// ---------------------------------------------------------------- 色

static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
static Brush Solid(string hex) { var b = new SolidColorBrush(C(hex)); b.Freeze(); return b; }
static Brush Linear(string a, string b, Point p0, Point p1)
{
    var g = new LinearGradientBrush(C(a), C(b), p0, p1) { MappingMode = BrushMappingMode.Absolute };
    g.Freeze();
    return g;
}
static Pen PenOf(string hex, double w, PenLineCap cap = PenLineCap.Round)
{
    var p = new Pen(Solid(hex), w) { StartLineCap = cap, EndLineCap = cap, LineJoin = PenLineJoin.Round };
    p.Freeze();
    return p;
}
static Geometry Poly(params Point[] pts)
{
    var g = new StreamGeometry();
    using (var c = g.Open())
    {
        c.BeginFigure(pts[0], true, true);
        c.PolyLineTo(pts[1..], true, true);
    }
    g.Freeze();
    return g;
}

// ---------------------------------------------------------------- アプリのアイコン

static void DrawApp(DrawingContext dc, int px)
{
    bool small = px <= 32;
    // タイル
    var tile = new RectangleGeometry(new Rect(12, 12, 232, 232), 56, 56);
    dc.DrawGeometry(Linear("#0F766E", "#1D4ED8", new Point(12, 12), new Point(244, 244)), null, tile);
    // 上半分にやわらかい光
    dc.DrawGeometry(Linear("#38FFFFFF", "#00FFFFFF", new Point(0, 12), new Point(0, 150)), null, tile);

    // 箱 (斜め上から見た立体)
    double fx = small ? 46 : 52, fy = small ? 104 : 104, fw = small ? 124 : 118, fh = small ? 104 : 100, dx = small ? 34 : 32, dy = small ? 24 : 22;
    var top = Poly(new(fx, fy), new(fx + dx, fy - dy), new(fx + fw + dx, fy - dy), new(fx + fw, fy));
    var side = Poly(new(fx + fw, fy), new(fx + fw + dx, fy - dy), new(fx + fw + dx, fy + fh - dy), new(fx + fw, fy + fh));
    var front = new RectangleGeometry(new Rect(fx, fy, fw, fh));
    // 足元のやわらかい影
    var shadow = new RadialGradientBrush(C("#66000000"), C("#00000000")) { Center = new Point(0.5, 0.5), GradientOrigin = new Point(0.5, 0.5) };
    shadow.Freeze();
    dc.DrawEllipse(shadow, null, new Point(fx + (fw + dx) / 2, fy + fh + 2), (fw + dx) * 0.62, 14);
    dc.DrawGeometry(Solid("#F8FAFC"), null, top);
    dc.DrawGeometry(Linear("#CBD5E1", "#94A3B8", new Point(fx + fw, 0), new Point(fx + fw + dx, 0)), null, side);
    dc.DrawGeometry(Linear("#FFFFFF", "#E2E8F0", new Point(0, fy), new Point(0, fy + fh)), null, front);
    var edge = PenOf("#1E3A8A", small ? 0 : 0.01);

    // ファスナー: 正面の中央を縦に、上面は奥へ
    double zx = fx + fw / 2;
    var zipBrush = Solid("#1E3A8A");
    if (small)
    {
        dc.DrawLine(PenOf("#1E3A8A", 14, PenLineCap.Flat), new(zx, fy), new(zx, fy + fh));
        dc.DrawLine(PenOf("#1E3A8A", 12, PenLineCap.Flat), new(zx, fy), new(zx + dx, fy - dy));
    }
    else
    {
        // 上面: 奥へ向かうファスナー (線のみ)
        dc.DrawLine(PenOf("#1E3A8A", 7, PenLineCap.Round), new(zx, fy), new(zx + dx * 0.92, fy - dy * 0.92));
        // 正面: 中心線と、左右交互にかみ合う歯
        dc.DrawLine(PenOf("#1E3A8A", 3, PenLineCap.Flat), new(zx, fy), new(zx, fy + fh));
        for (int i = 0; i < 9; i++)
        {
            double y = fy + 3 + i * 10.8;
            dc.DrawRoundedRectangle(zipBrush, null, new Rect(i % 2 == 0 ? zx - 10 : zx, y, 10, 6.5), 2, 2);
        }
    }
    // 引き手 (金色)
    var tab = new RectangleGeometry(new Rect(zx - (small ? 11 : 9), fy + (small ? 18 : 16), small ? 22 : 18, small ? 38 : 34), small ? 5 : 5, small ? 5 : 5);
    dc.DrawGeometry(Linear("#FCD34D", "#F59E0B", new Point(0, fy + 16), new Point(0, fy + 50)), PenOf("#B45309", small ? 3 : 2.5), tab);
    if (!small) dc.DrawRoundedRectangle(Solid("#B45309"), null, new Rect(zx - 4, fy + 22, 8, 10), 3, 3);

    // 検証済みバッジ
    double bx = small ? 186 : 188, by = small ? 186 : 188, br = small ? 54 : 46;
    dc.DrawEllipse(Linear("#22C55E", "#15803D", new Point(bx - br, by - br), new Point(bx + br, by + br)), PenOf("#FFFFFF", small ? 12 : 8), new Point(bx, by), br, br);
    double s = br / 46.0;
    var check = new StreamGeometry();
    using (var c = check.Open())
    {
        c.BeginFigure(new Point(bx - 21 * s, by + 1 * s), false, false);
        c.LineTo(new Point(bx - 6 * s, by + 16 * s), true, true);
        c.LineTo(new Point(bx + 22 * s, by - 15 * s), true, true);
    }
    check.Freeze();
    dc.DrawGeometry(null, PenOf("#FFFFFF", small ? 20 : 13), check);
}

// ---------------------------------------------------------------- ファイル (関連付けたアーカイブ) のアイコン

static void DrawFile(DrawingContext dc, int px)
{
    bool small = px <= 32;
    double l = small ? 36 : 44, r = small ? 220 : 212, tTop = 12, b = 244, fold = small ? 56 : 52;
    var page = Poly(new(l, tTop), new(r - fold, tTop), new(r, tTop + fold), new(r, b), new(l, b));
    // 影
    dc.PushOpacity(0.18);
    dc.DrawGeometry(Brushes.Black, null, Poly(new(l + 4, tTop + 6), new(r - fold + 4, tTop + 6), new(r + 4, tTop + fold + 6), new(r + 4, b + 4), new(l + 4, b + 4)));
    dc.Pop();
    dc.DrawGeometry(Linear("#FFFFFF", "#F1F5F9", new Point(0, tTop), new Point(0, b)), PenOf("#64748B", small ? 8 : 5), page);
    dc.DrawGeometry(Solid("#CBD5E1"), PenOf("#64748B", small ? 8 : 5), Poly(new(r - fold, tTop), new(r - fold, tTop + fold), new(r, tTop + fold)));

    // ファスナー (書類の中央を上から)
    double zx = (l + r - fold) / 2 + (small ? 4 : 0);
    if (small)
    {
        dc.DrawLine(PenOf("#0F766E", 26, PenLineCap.Flat), new(zx, tTop + 6), new(zx, 130));
    }
    else
    {
        for (int i = 0; i < 9; i++)
        {
            double y = tTop + 8 + i * 13;
            double x = i % 2 == 0 ? zx - 14 : zx;
            dc.DrawRoundedRectangle(Solid("#0F766E"), null, new Rect(x, y, 14, 9), 2.5, 2.5);
        }
    }
    var tab = new RectangleGeometry(new Rect(zx - (small ? 18 : 14), small ? 124 : 128, small ? 36 : 28, small ? 56 : 48), 7, 7);
    dc.DrawGeometry(Linear("#FCD34D", "#F59E0B", new Point(0, 128), new Point(0, 176)), PenOf("#B45309", small ? 6 : 3), tab);
    if (!small) dc.DrawRoundedRectangle(Solid("#B45309"), null, new Rect(zx - 5, 136, 10, 14), 4, 4);

    // VeriArc のバッジ (右下)
    double bs = small ? 104 : 84, bx = r - bs + (small ? 12 : 16), by = b - bs + (small ? 8 : 12);
    var badge = new RectangleGeometry(new Rect(bx, by, bs, bs), bs * 0.24, bs * 0.24);
    dc.DrawGeometry(Linear("#0F766E", "#1D4ED8", new Point(bx, by), new Point(bx + bs, by + bs)), PenOf("#FFFFFF", small ? 10 : 6), badge);
    double cx = bx + bs / 2, cy = by + bs / 2, s = bs / 84.0;
    var check = new StreamGeometry();
    using (var c = check.Open())
    {
        c.BeginFigure(new Point(cx - 20 * s, cy + 1 * s), false, false);
        c.LineTo(new Point(cx - 6 * s, cy + 15 * s), true, true);
        c.LineTo(new Point(cx + 21 * s, cy - 14 * s), true, true);
    }
    check.Freeze();
    dc.DrawGeometry(null, PenOf("#FFFFFF", small ? 18 : 11), check);
}

// ---------------------------------------------------------------- 書き出し

static byte[] Render(int px, Action<DrawingContext, int> draw)
{
    var dv = new DrawingVisual();
    RenderOptions.SetEdgeMode(dv, EdgeMode.Unspecified);
    using (var dc = dv.RenderOpen())
    {
        dc.PushTransform(new ScaleTransform(px / 256.0, px / 256.0));
        draw(dc, px);
        dc.Pop();
    }
    var rtb = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
    rtb.Render(dv);
    var enc = new PngBitmapEncoder();
    enc.Frames.Add(BitmapFrame.Create(rtb));
    using var ms = new MemoryStream();
    enc.Save(ms);
    return ms.ToArray();
}

static void WritePng(string path, int px, Action<DrawingContext, int> draw) => File.WriteAllBytes(path, Render(px, draw));

static void WriteIco(string path, int[] sizes, Action<DrawingContext, int> draw)
{
    var images = sizes.Select(s => Render(s, draw)).ToArray();
    using var fs = File.Create(path);
    using var bw = new BinaryWriter(fs);
    bw.Write((ushort)0); bw.Write((ushort)1); bw.Write((ushort)sizes.Length);
    int offset = 6 + 16 * sizes.Length;
    for (int i = 0; i < sizes.Length; i++)
    {
        byte d = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
        bw.Write(d); bw.Write(d); bw.Write((byte)0); bw.Write((byte)0);
        bw.Write((ushort)1); bw.Write((ushort)32);
        bw.Write(images[i].Length); bw.Write(offset);
        offset += images[i].Length;
    }
    foreach (var img in images) bw.Write(img);
}

void WritePreview(string path)
{
    // 各サイズを実寸と拡大 (4 倍、補間なし) で並べ、ライト/ダーク両方の背景で確認する
    int[] show = [16, 24, 32, 256];
    int w = 40 + show.Sum(s => (s == 256 ? 120 : Math.Max(s * (s <= 48 ? 4 : 1), 64)) + 24), h = 2 * 320;
    var dv = new DrawingVisual();
    using (var dc = dv.RenderOpen())
    {
        dc.DrawRectangle(Solid("#F3F3F3"), null, new Rect(0, 0, w, h / 2));
        dc.DrawRectangle(Solid("#202020"), null, new Rect(0, h / 2, w, h / 2));
        int row = 0;
        foreach (var draw in new Action<DrawingContext, int>[] { DrawApp, DrawFile })
        {
            for (int bg = 0; bg < 2; bg++)
            {
                double x = 20, y = 20 + bg * (h / 2) + row * 150;
                foreach (int s in show)
                {
                    var img = new BitmapImage();
                    img.BeginInit();
                    img.StreamSource = new MemoryStream(Render(s, draw));
                    img.EndInit();
                    int scale = s <= 48 ? 4 : 1;
                    double size = s * scale;
                    if (s == 256) size = 120;
                    var group = new DrawingGroup();
                    RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.NearestNeighbor);
                    group.Children.Add(new ImageDrawing(img, new Rect(x, y, size, size)));
                    dc.DrawDrawing(group);
                    x += Math.Max(size, 64) + 24;
                }
            }
            row++;
        }
    }
    var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
    rtb.Render(dv);
    var enc = new PngBitmapEncoder();
    enc.Frames.Add(BitmapFrame.Create(rtb));
    using var fs = File.Create(path);
    enc.Save(fs);
}
