#:property TargetFramework=net10.0
#:property PublishAot=false
#:package SkiaSharp@2.88.9
#:package SkiaSharp.NativeAssets.Linux@2.88.9
// .NET 10 · 在项目目录运行 dotnet run --file Packaging/Icons.cs -- Assets
// 每个尺寸直接绘制 LR 轮廓。小尺寸的边界对齐到像素，不依赖机器安装的字体。
using SkiaSharp;

if (args.Length != 1 || !Directory.Exists(args[0]))
    throw new ArgumentException("请传入 Assets 目录");
string output = args[0];
var shell = new Palette("2B2B3A", "FFFFFF", "FFFFFF", "737C98");
WritePng("icon.png", shell);
WritePng("icon-one-dark.png", new("252C38", "F4F7FF", "78CAFF", "7899BB"));
WritePng("icon-one-light.png", new("F7FAFF", "22304A", "1666A2", "506B93"));
WritePng("icon-vscode.png", new("123F71", "FFFFFF", "9BE0FF", "51A6E9"));
WritePng("icon-idea.png", new("302640", "FFF8FD", "FFC280", "C891EF"));
WritePng("icon-amoled.png", new("05060A", "FFFFFF", "64F3DD", "56B4B0"));

int[] sizes = [16, 20, 24, 28, 30, 32, 36, 40, 44, 48, 60, 64, 72, 80, 96, 128, 256];
var frames = sizes.Select(n =>
{
    using var bitmap = Draw(n, shell);
    return n <= 48 ? Dib(bitmap) : Png(bitmap);
}).ToArray();
using var ico = new BinaryWriter(File.Create(Path.Combine(output, "appicon.ico")));
ico.Write((ushort)0);
ico.Write((ushort)1);
ico.Write((ushort)sizes.Length);
int offset = 6 + 16 * sizes.Length;
for (int i = 0; i < sizes.Length; i++)
{
    int n = sizes[i];
    ico.Write((byte)(n == 256 ? 0 : n));
    ico.Write((byte)(n == 256 ? 0 : n));
    ico.Write((ushort)0);
    ico.Write((ushort)1);
    ico.Write((ushort)32);
    ico.Write(frames[i].Length);
    ico.Write(offset);
    offset += frames[i].Length;
}
foreach (var data in frames) ico.Write(data);

void WritePng(string name, Palette palette)
{
    using var bitmap = Draw(256, palette);
    File.WriteAllBytes(Path.Combine(output, name), Png(bitmap));
}

static byte[] Png(SKBitmap bitmap)
{
    using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
    return data.ToArray();
}

static SKBitmap Draw(int n, Palette palette)
{
    var bmp = new SKBitmap(n, n, SKColorType.Bgra8888, SKAlphaType.Premul);
    using var canvas = new SKCanvas(bmp);
    using var paint = new SKPaint { IsAntialias = true };
    canvas.Clear(SKColors.Transparent);
    float Px(float value) => MathF.Round(value * n, MidpointRounding.AwayFromZero);
    float pad = Math.Max(1, Px(.05f)), radius = (n - 2 * pad) * .22f;
    float edge = Math.Clamp(n * .018f, .65f, 3.5f);
    var tile = new SKRect(pad, pad, n - pad, n - pad);
    paint.Color = SKColor.Parse(palette.Edge);
    canvas.DrawRoundRect(tile, radius, radius, paint);
    tile.Inflate(-edge, -edge);
    paint.Color = SKColor.Parse(palette.Tile);
    canvas.DrawRoundRect(tile, radius - edge, radius - edge, paint);

    // 小于 32 像素时给 L 的底边和 R 的字腔留出整像素，避免两字粘连。
    float top = Px(n < 32 ? .25f : .285f), bottom = n - top;
    float left = Px(.1875f), stem = Math.Max(2, Px(.096f)), foot = Px(.4375f);
    float x = Px(.50f), right = n - left, h = bottom - top, w = right - x;
    paint.Color = SKColor.Parse(palette.L);
    using var l = new SKPath();
    l.MoveTo(left, top);
    l.LineTo(left + stem, top);
    l.LineTo(left + stem, bottom - stem);
    l.LineTo(foot, bottom - stem);
    l.LineTo(foot, bottom);
    l.LineTo(left, bottom);
    l.Close();
    canvas.DrawPath(l, paint);

    paint.Color = SKColor.Parse(palette.R);
    using var r = new SKPath { FillType = SKPathFillType.EvenOdd };
    r.MoveTo(x, top);
    r.LineTo(x + .47f * w, top);
    r.CubicTo(x + .81f * w, top, right, top + h * .10f, right, top + h * .30f);
    r.CubicTo(right, top + h * .44f, x + .89f * w, top + h * .53f, x + .70f * w, top + h * .57f);
    r.LineTo(right + .08f * w, bottom);
    r.LineTo(right - stem, bottom);
    r.LineTo(x + .45f * w, top + h * .62f);
    r.LineTo(x + stem, top + h * .62f);
    r.LineTo(x + stem, bottom);
    r.LineTo(x, bottom);
    r.Close();
    float counterTop = MathF.Round(top + .16f * h), counterBottom = MathF.Round(top + .45f * h);
    float inset = n < 32 ? Math.Max(1, stem - 1) : stem;
    r.MoveTo(x + stem, counterTop);
    r.LineTo(x + .48f * w, counterTop);
    r.CubicTo(right - inset * .76f, counterTop, right - inset * .76f, counterBottom, x + .48f * w, counterBottom);
    r.LineTo(x + stem, counterBottom);
    r.Close();
    canvas.DrawPath(r, paint);
    return bmp;
}

// 小图使用自带 AND 掩码的 32 位 DIB。高度包含颜色与掩码，掩码逐行对齐到 4 字节。
static byte[] Dib(SKBitmap bmp)
{
    int n = bmp.Width, stride = ((n + 31) / 32) * 4;
    var mask = new byte[stride * n];
    using var ms = new MemoryStream();
    using var writer = new BinaryWriter(ms);
    writer.Write(40);
    writer.Write(n);
    writer.Write(2 * n);
    writer.Write((ushort)1);
    writer.Write((ushort)32);
    writer.Write(0);
    writer.Write(n * n * 4);
    writer.Write(new byte[16]);
    for (int row = 0; row < n; row++)
    for (int x = 0; x < n; x++)
    {
        var c = bmp.GetPixel(x, n - 1 - row);
        writer.Write((uint)c);
        if (c.Alpha == 0) mask[row * stride + x / 8] |= (byte)(128 >> (x % 8));
    }
    writer.Write(mask);
    return ms.ToArray();
}

record Palette(string Tile, string L, string R, string Edge);
