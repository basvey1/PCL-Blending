using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace SchematicKit;

public sealed partial class SchematicViewer3D
{
    private readonly Image _voxelImage = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private CancellationTokenSource? _frameWork;
    private FrameView? _requestedView;
    private long _frameRevision;
    private bool _renderingFrame;
    private double _motionMsPerPixel;

    private readonly record struct FrameView(Point3D Eye, Vector3D Forward, Vector3D Right, Vector3D Up,
        int Width, int Height, int Top, double Near);

    private void ShowVoxelView()
    {
        _spinTimer.Stop();
        FinishIntro();
        _useVoxelView = true;
        _viewport.Visibility = Visibility.Collapsed;
        if (_voxelImage.Parent is null) ((Grid)Content).Children.Add(_voxelImage);
        RenderOptions.SetBitmapScalingMode(_voxelImage, BitmapScalingMode.NearestNeighbor);
        _voxelImage.Visibility = Visibility.Visible;
    }

    private void RequestVoxelFrame()
    {
        if (!_useVoxelView || !IsLoaded || _voxelScene is null || _sceneTransform is null ||
            ActualWidth < 1 || ActualHeight < 1) return;
        var inverse = _sceneTransform.Value;
        if (!inverse.HasInverse) return;
        inverse.Invert();
        double slope = Math.Tan(_camera.FieldOfView * Math.PI / 360);
        var dpi = VisualTreeHelper.GetDpi(this);
        double scale = Math.Min(dpi.DpiScaleX, Math.Min(1400 / ActualWidth, 1000 / ActualHeight));
        var next = new FrameView(inverse.Transform(_camera.Position), inverse.Transform(new Vector3D(0, 0, -1)),
            inverse.Transform(new Vector3D(slope, 0, 0)),
            inverse.Transform(new Vector3D(0, slope * ActualHeight / ActualWidth, 0)),
            Math.Max(1, (int)(ActualWidth * scale)), Math.Max(1, (int)(ActualHeight * scale)),
            Math.Min(MaxLayer, _visibleLayer ?? MaxLayer), _camera.NearPlaneDistance);
        if (_requestedView == next && _frameWork?.IsCancellationRequested != true && _voxelImage.Source is not null) return;
        _requestedView = next;
        _frameRevision++;
        if (_refiningFrame) _frameWork?.Cancel();
        if (!_renderingFrame) RenderVoxelFrames();
    }

    private async void RenderVoxelFrames()
    {
        _renderingFrame = true;
        try {
            while (IsLoaded && _useVoxelView && _requestedView is { } view) {
                long revision = _frameRevision;
                using var work = new CancellationTokenSource();
                _frameWork = work;
                var scene = _voxelScene!;
                try {
                    double motionScale = MotionScale(view);
                    long started = System.Diagnostics.Stopwatch.GetTimestamp();
                    var quick = await Task.Run(() => scene.Render(view, motionScale, work.Token));
                    work.Token.ThrowIfCancellationRequested();
                    double cost = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds /
                        ((double)quick.PixelWidth * quick.PixelHeight);
                    _motionMsPerPixel = _motionMsPerPixel == 0 ? cost : .6 * _motionMsPerPixel + .4 * cost;
                    if (!_useVoxelView || !IsLoaded) break;
                    _voxelImage.Source = quick;
                    if (revision != _frameRevision) continue;
                    if (quick.PixelWidth != view.Width || quick.PixelHeight != view.Height) {
                        _refiningFrame = true;
                        await Task.Delay(55, work.Token);
                        if (revision != _frameRevision) continue;
                        var sharp = await Task.Run(() => scene.Render(view, 1, work.Token));
                        if (revision == _frameRevision && _useVoxelView && IsLoaded) _voxelImage.Source = sharp;
                    }
                    if (revision == _frameRevision) break;
                } catch (OperationCanceledException) when (work.IsCancellationRequested) {
                    if (revision == _frameRevision) break;
                } finally { _refiningFrame = false; _frameWork = null; }
            }
        } catch (Exception ex) { SchematicOptions.Log(ex, "绘制投影视野失败"); }
        finally { _renderingFrame = false; }
    }

    private bool _refiningFrame;

    private double MotionScale(FrameView view)
    {
        // Keep detail across the whole viewport while reserving time for the next pointer update.
        // Small windows can render directly at their settled resolution.
        double floor = Math.Max(.70, Math.Min(1, 640d / Math.Max(view.Width, view.Height)));
        double predictedMs = _motionMsPerPixel * view.Width * view.Height;
        return predictedMs > 0 ? Math.Clamp(Math.Sqrt(50 / predictedMs), floor, 1) : Math.Max(floor, .85);
    }

    private sealed partial class VoxelScene
    {
        public BitmapSource Render(FrameView view, double scale, CancellationToken token)
        {
            int w = Math.Max(1, (int)Math.Round(view.Width * scale)), h = Math.Max(1, (int)Math.Round(view.Height * scale));
            var pixels = new int[w * h];
            var eye = view.Eye - new Vector3D(_region.MinX, _region.MinY, _region.MinZ);
            var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) };
            int height = Math.Clamp(view.Top - _region.MinY + 1, 0, _height);
            double texelsPerDepth = 2 * view.Right.Length * TextureAtlas.TileSize / view.Width;
            if (height > 0 && _bricks.Length > 0) Parallel.For(0, h, options, y => {
                var row = view.Forward + (1 - (2d * y + 1) / h) * view.Up;
                for (int x = 0; x < w; x++) {
                    if ((x & 31) == 0) token.ThrowIfCancellationRequested();
                    pixels[y * w + x] = Trace(eye, row + ((2d * x + 1) / w - 1) * view.Right, height, view.Near, texelsPerDepth);
                }
            });
            token.ThrowIfCancellationRequested();
            var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
            image.Freeze();
            return image;
        }

        private int Trace(Point3D o, Vector3D d, int height, double near, double texelsPerDepth)
        {
            double enter = near, exit = double.PositiveInfinity;
            int face = 1;
            if (!Clip(o.X, d.X, _width, 0, ref enter, ref exit, ref face) ||
                !Clip(o.Y, d.Y, height, 1, ref enter, ref exit, ref face) ||
                !Clip(o.Z, d.Z, _length, 2, ref enter, ref exit, ref face)) return 0;
            double ix = d.X == 0 ? 0 : 1 / d.X, iy = d.Y == 0 ? 0 : 1 / d.Y, iz = d.Z == 0 ? 0 : 1 / d.Z;
            double t = enter;
            int lastBrickX = -1, lastBrickY = -1, lastBrickZ = -1, brickId = -1, skip = 8;
            int alpha = 0, red = 0, green = 0, blue = 0;
            bool inWater = false;
            while (t < exit) {
                var p = o + (t + 0.000001) * d;
                int x = (int)Math.Floor(p.X), y = (int)Math.Floor(p.Y), z = (int)Math.Floor(p.Z);
                if ((uint)x >= _width || (uint)y >= height || (uint)z >= _length) break;
                int bx = x >> 3, by = y >> 3, bz = z >> 3;
                if (bx != lastBrickX || by != lastBrickY || bz != lastBrickZ) {
                    brickId = FindBrick(bx, by, bz, out skip);
                    lastBrickX = bx; lastBrickY = by; lastBrickZ = bz;
                }
                int local = LocalIndex(x, y, z);
                int step = brickId < 0 ? skip : (_bricks[brickId].OccupiedOctants & (1 << Octant(local))) == 0 ? 4 : 1;
                double tx = Boundary(o.X, ix, x, step), ty = Boundary(o.Y, iy, y, step), tz = Boundary(o.Z, iz, z, step);
                double next = Math.Min(tx, Math.Min(ty, tz));
                int state = step == 1 ? StateAt(_bricks[brickId], local) : 0;
                if (state == 0) inWater = false;
                else {
                    var shape = _shapes[state];
                    if (!shape.Water || !inWater) {
                        int mip = System.Numerics.BitOperations.Log2((uint)Math.Clamp(t * texelsPerDepth, 1, 16));
                        int color = shape.Triangles.Length == 0
                            ? CubePixel(shape, face, d, p.X - x, p.Y - y, p.Z - z, mip)
                            : ModelPixel(shape.Triangles, new Point3D(p.X - x, p.Y - y, p.Z - z), d, next - t, mip);
                        int a = (int)((uint)color >> 24);
                        if (shape.Water) a = Math.Min(a, 192);
                        int weight = ((255 - alpha) * a + 127) / 255;
                        red += weight * ((color >> 16) & 255);
                        green += weight * ((color >> 8) & 255);
                        blue += weight * (color & 255);
                        alpha += weight;
                        if (alpha >= 254) break;
                    }
                    inWater = shape.Water;
                }
                face = tx <= ty && tx <= tz ? 0 : ty <= tz ? 1 : 2;
                t = Math.Max(t + .000001, next);
            }
            return (alpha << 24) | ((red / 255) << 16) | ((green / 255) << 8) | (blue / 255);
        }

        private static bool Clip(double origin, double direction, int size, int axis,
            ref double enter, ref double exit, ref int face)
        {
            if (Math.Abs(direction) < 1e-14) return origin >= 0 && origin < size;
            double a = -origin / direction, b = (size - origin) / direction;
            if (a > b) (a, b) = (b, a);
            if (a > enter) { enter = a; face = axis; }
            exit = Math.Min(exit, b);
            return enter < exit;
        }

        private static double Boundary(double origin, double inverse, int cell, int step) => inverse == 0
            ? double.PositiveInfinity : ((cell & -step) + (inverse > 0 ? step : 0) - origin) * inverse;

        private int CubePixel(RayShape shape, int face, Vector3D d, double x, double y, double z, int mip)
        {
            Rect uv;
            double u, v, light;
            switch (face) {
                case 0: uv = shape.Faces.Side; u = d.X > 0 ? z : 1 - z; v = 1 - y; light = .78; break;
                case 1: uv = d.Y < 0 ? shape.Faces.Top : shape.Faces.Bottom; u = x; v = d.Y < 0 ? z : 1 - z; light = d.Y < 0 ? 1 : .68; break;
                default: uv = shape.Faces.Side; u = d.Z < 0 ? x : 1 - x; v = 1 - y; light = .88; break;
            }
            return Sample(uv.X + u * uv.Width, uv.Y + v * uv.Height, shape.Lava ? 1 : light, mip);
        }

        private int ModelPixel(RayTriangle[] triangles, Point3D origin, Vector3D direction, double limit, int mip)
        {
            int pixel = 0;
            double best = limit + .00001;
            foreach (ref readonly var tri in triangles.AsSpan()) {
                double det = Vector3D.DotProduct(direction, tri.Normal);
                if (Math.Abs(det) < 1e-10) continue;
                var delta = origin - tri.A;
                double hit = -Vector3D.DotProduct(delta, tri.Normal) / det;
                if (hit < -.00001 || hit >= best) continue;
                var local = delta + hit * direction;
                double u = Vector3D.DotProduct(local, tri.AlongU);
                if (u < -1e-6 || u > 1.000001) continue;
                double v = Vector3D.DotProduct(local, tri.AlongV);
                if (v < -1e-6 || u + v > 1.000001) continue;
                var uv = tri.Uv + u * tri.U + v * tri.V;
                int candidate = Sample(uv.X, uv.Y, tri.Light, mip);
                if ((uint)candidate >> 24 == 0) continue;
                pixel = candidate; best = hit;
            }
            return pixel;
        }

        private int Sample(double u, double v, double light, int mip)
        {
            int w = _textureWidth >> mip, h = _textureHeight >> mip;
            int px = Math.Clamp((int)(u * w), 0, w - 1);
            int py = Math.Clamp((int)(v * h), 0, h - 1);
            int color = _pixels[mip][py * w + px];
            return (color & unchecked((int)0xff000000)) | ((int)(((color >> 16) & 255) * light) << 16)
                | ((int)(((color >> 8) & 255) * light) << 8) | (int)((color & 255) * light);
        }
    }
}
