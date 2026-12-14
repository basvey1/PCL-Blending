using BitOperations = System.Numerics.BitOperations;
using System.Windows;
using System.Windows.Media.Media3D;

namespace SchematicKit;

public sealed partial class SchematicViewer3D
{
    private VoxelScene BuildVoxelScene(IEnumerable<SchematicBlock> blocks, CancellationToken token)
    {
        int capacity = blocks.TryGetNonEnumeratedCount(out int n) ? n : 0;
        var entries = new List<BlockEntry>(capacity);
        var states = new Dictionary<(string, string?), int>();
        var faces = new Dictionary<string, BlockFaces>(StringComparer.OrdinalIgnoreCase);
        var shapes = new List<RayShape> { default! };
        foreach (var block in blocks) {
            token.ThrowIfCancellationRequested();
            var state = (block.Name, block.Properties);
            if (!states.TryGetValue(state, out int id)) {
                if (!_textures.IsMissing(block.Name)) {
                    var voxel = CreateVoxel(block.Name, block.Properties, faces);
                    if (CreateRayShape(voxel) is { } shape) {
                        id = shapes.Count;
                        shapes.Add(shape);
                    }
                }
                states.Add(state, id);
            }
            if (id == 0) continue;
            int x = block.X - _bounds.MinX, y = block.Y - _bounds.MinY, z = block.Z - _bounds.MinZ;
            ulong key = (BrickKey(x >> 3, y >> 3, z >> 3) << 9) | (uint)LocalIndex(x, y, z);
            entries.Add(new BlockEntry(key, entries.Count, id));
        }
        entries.Sort(static (a, b) => a.Key != b.Key ? a.Key.CompareTo(b.Key) : a.Order.CompareTo(b.Order));
        return new VoxelScene(_bounds, entries, shapes.ToArray(), _textures.Image, token);
    }

    private RayShape? CreateRayShape(Voxel voxel)
    {
        bool water = voxel.Id == "water", lava = voxel.Id == "lava";
        if (voxel.Model is { UseFastPath: true } || water || lava || voxel.WholeCube)
            return new RayShape(voxel.Faces, [], water, lava);

        var builder = new MeshBuilder { IsPrototype = true };
        AddDetailedBlock(builder, voxel, 0, 0, 0, null);
        var mesh = builder.ToMeshGeometry3D();
        if (mesh.Positions.Count == 0) return null;
        if (voxel.Model is null && mesh.Positions.Count == 24 &&
            mesh.Positions.All(p => p.X is 0 or 1 && p.Y is 0 or 1 && p.Z is 0 or 1))
            return new RayShape(voxel.Faces, [], false, false);
        var triangles = new RayTriangle[mesh.TriangleIndices.Count / 3];
        for (int i = 0; i < triangles.Length; i++) {
            int a = mesh.TriangleIndices[i * 3], b = mesh.TriangleIndices[i * 3 + 1], c = mesh.TriangleIndices[i * 3 + 2];
            triangles[i] = new RayTriangle(mesh.Positions[a], mesh.Positions[b] - mesh.Positions[a],
                mesh.Positions[c] - mesh.Positions[a], mesh.TextureCoordinates[a],
                mesh.TextureCoordinates[b] - mesh.TextureCoordinates[a], mesh.TextureCoordinates[c] - mesh.TextureCoordinates[a]);
        }
        return new RayShape(voxel.Faces, triangles, false, false);
    }

    private readonly record struct BlockEntry(ulong Key, int Order, int State);
    private sealed record RayShape(BlockFaces Faces, RayTriangle[] Triangles, bool Water, bool Lava);
    private readonly struct RayTriangle
    {
        public readonly Point3D A;
        public readonly Vector3D Normal, AlongU, AlongV;
        public readonly Point Uv;
        public readonly Vector U, V;
        public readonly double Light;

        public RayTriangle(Point3D a, Vector3D ab, Vector3D ac, Point uv, Vector u, Vector v)
        {
            A = a;
            Uv = uv;
            U = u;
            V = v;
            Normal = Vector3D.CrossProduct(ab, ac);
            double inverse = Normal.LengthSquared < 1e-20 ? 0 : 1 / Normal.LengthSquared;
            AlongU = Vector3D.CrossProduct(ac, Normal) * inverse;
            AlongV = Vector3D.CrossProduct(Normal, ab) * inverse;
            Light = Math.Abs(Normal.Y) >= Math.Max(Math.Abs(Normal.X), Math.Abs(Normal.Z)) ? 1 :
                Math.Abs(Normal.X) > Math.Abs(Normal.Z) ? .78 : .88;
        }
    }
    private static int LocalIndex(int x, int y, int z) => ((y & 7) << 6) | ((z & 7) << 3) | (x & 7);

    private static ulong BrickKey(int x, int y, int z) => Spread((uint)x) | (Spread((uint)y) << 1) | (Spread((uint)z) << 2);
    private static ulong Spread(uint value)
    {
        ulong v = value & 0x1fffffU;
        v = (v | v << 32) & 0x001f00000000ffffUL;
        v = (v | v << 16) & 0x001f0000ff0000ffUL;
        v = (v | v << 8) & 0x100f00f00f00f00fUL;
        v = (v | v << 4) & 0x10c30c30c30c30c3UL;
        return (v | v << 2) & 0x1249249249249249UL;
    }

    private sealed partial class VoxelScene
    {
        private readonly record struct Brick(int Offset, int Count, bool Dense, byte OccupiedOctants = 0);
        private readonly RenderBounds _region;
        private readonly int _width, _height, _length, _bricksX, _bricksZ;
        private readonly int[]? _directory;
        private readonly ulong[] _keys;
        private readonly Brick[] _bricks;
        private readonly ushort[] _sparseOffsets;
        private readonly int[] _states;
        private readonly RayShape[] _shapes;
        // 过滤后的图集在同一方块的纹理内取样，防止远景缩小时产生纹理噪点。
        private readonly int[][] _pixels = new int[5][];
        private readonly int _textureWidth, _textureHeight;

        public VoxelScene(RenderBounds region, List<BlockEntry> entries, RayShape[] shapes,
            System.Windows.Media.Imaging.BitmapSource image, CancellationToken token)
        {
            _region = region;
            _width = (int)region.Width; _height = (int)region.Height; _length = (int)region.Length;
            _bricksX = (_width + 7) >> 3; _bricksZ = (_length + 7) >> 3;
            long directorySize = (long)_bricksX * _bricksZ * ((_height + 7) >> 3);
            if (directorySize <= 1_500_000) _directory = new int[(int)directorySize];
            _shapes = shapes;
            _textureWidth = image.PixelWidth; _textureHeight = image.PixelHeight;
            _pixels[0] = new int[_textureWidth * _textureHeight];
            image.CopyPixels(_pixels[0], _textureWidth * 4, 0);
            for (int level = 1; level < _pixels.Length; level++) {
                int w = _textureWidth >> level, h = _textureHeight >> level;
                var target = _pixels[level] = new int[w * h];
                var sourcePixels = _pixels[level - 1];
                for (int y = 0; y < h; y++) {
                    token.ThrowIfCancellationRequested();
                    for (int x = 0; x < w; x++) {
                        int i = y * 4 * w + 2 * x;
                        target[y * w + x] = Average(sourcePixels[i], sourcePixels[i + 1],
                            sourcePixels[i + 2 * w], sourcePixels[i + 2 * w + 1]);
                    }
                }
            }

            var keys = new List<ulong>();
            var bricks = new List<Brick>();
            int sparseCount = 0, denseCount = 0;
            for (int i = 0; i < entries.Count;) {
                token.ThrowIfCancellationRequested();
                ulong key = entries[i].Key >> 9;
                int start = i++;
                while (i < entries.Count && entries[i].Key >> 9 == key) i++;
                int count = i - start;
                keys.Add(key);
                if (count >= 96) { bricks.Add(new Brick(denseCount, count, true)); denseCount += 512; }
                else { bricks.Add(new Brick(sparseCount, count, false)); sparseCount += count; }
            }
            _keys = keys.ToArray(); _bricks = bricks.ToArray();
            _sparseOffsets = new ushort[sparseCount];
            _states = new int[sparseCount + denseCount];
            int source = 0;
            for (int b = 0; b < _bricks.Length; b++) {
                token.ThrowIfCancellationRequested();
                var brick = _bricks[b];
                if (_directory is not null) {
                    ulong k = _keys[b];
                    int x = Gather(k), y = Gather(k >> 1), z = Gather(k >> 2);
                    _directory[(y * _bricksZ + z) * _bricksX + x] = b + 1;
                }
                if (brick.Dense) _bricks[b] = brick = brick with { Offset = brick.Offset + sparseCount };
                int unique = 0;
                byte occupied = 0;
                for (int i = 0; i < brick.Count; i++) {
                    var entry = entries[source++];
                    ushort pos = (ushort)(entry.Key & 511);
                    occupied |= (byte)(1 << Octant(pos));
                    if (brick.Dense) _states[brick.Offset + pos] = entry.State;
                    else {
                        if (unique == 0 || _sparseOffsets[brick.Offset + unique - 1] != pos)
                            _sparseOffsets[brick.Offset + unique++] = pos;
                        _states[brick.Offset + unique - 1] = entry.State;
                    }
                }
                _bricks[b] = brick with { Count = brick.Dense ? brick.Count : unique, OccupiedOctants = occupied };
            }
        }

        private static int Average(int a, int b, int c, int d)
        {
            int aa = (int)((uint)a >> 24), ab = (int)((uint)b >> 24), ac = (int)((uint)c >> 24), ad = (int)((uint)d >> 24);
            int sum = aa + ab + ac + ad;
            if (sum == 0) return 0;
            return ((sum / 4) << 24) | (Channel(16) << 16) | (Channel(8) << 8) | Channel(0);
            int Channel(int shift) => (((a >> shift) & 255) * aa + ((b >> shift) & 255) * ab +
                ((c >> shift) & 255) * ac + ((d >> shift) & 255) * ad) / sum;
        }

        private static int Gather(ulong key)
        {
            ulong v = key & 0x1249249249249249UL;
            v = (v ^ v >> 2) & 0x10c30c30c30c30c3UL;
            v = (v ^ v >> 4) & 0x100f00f00f00f00fUL;
            v = (v ^ v >> 8) & 0x001f0000ff0000ffUL;
            v = (v ^ v >> 16) & 0x001f00000000ffffUL;
            return (int)((v ^ v >> 32) & 0x1fffff);
        }

        private int FindBrick(int x, int y, int z, out int step)
        {
            step = 8;
            int slot = 0;
            if (_directory is not null) {
                slot = (y * _bricksZ + z) * _bricksX + x;
                int entry = Volatile.Read(ref _directory[slot]);
                if (entry > 0) return entry - 1;
                if (entry < 0) { step = -entry; return -1; }
            }
            ulong key = BrickKey(x, y, z);
            int index = Array.BinarySearch(_keys, key);
            if (index >= 0) return index;
            // The two adjacent Morton keys bound the largest aligned empty octant.
            int next = ~index;
            ulong difference = ulong.MaxValue;
            if (next > 0) difference = _keys[next - 1] ^ key;
            if (next < _keys.Length) difference = Math.Min(difference, _keys[next] ^ key);
            step <<= Math.Min(18, BitOperations.Log2(difference) / 3);
            if (_directory is not null) Volatile.Write(ref _directory[slot], -step);
            return -1;
        }

        private static int Octant(int local) => ((local >> 6) & 4) | ((local >> 4) & 2) | ((local >> 2) & 1);

        private int StateAt(Brick brick, int local)
        {
            if (brick.Dense) return _states[brick.Offset + local];
            int i = Array.BinarySearch(_sparseOffsets, brick.Offset, brick.Count, (ushort)local);
            return i < 0 ? 0 : _states[i];
        }
    }
}
