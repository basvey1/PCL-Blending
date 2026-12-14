// SPDX-License-Identifier: MPL-2.0
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PCLLF.Wpf.Glass;

// The queued color planes belong to one playback. Returning them to a
// process-wide array pool keeps video-sized buffers in memory after stopping.
internal sealed class VideoWallpaperBuffers(int capacity) : IDisposable {
    private readonly object _gate = new();
    private readonly Stack<FrameBuffer> _free = new(capacity);
    private int _size;
    private bool _disposed;

    internal FrameBuffer Rent(int size) {
        lock (_gate) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_size != size) {
                ReleaseFree();
                _size = size;
            }
            return _free.TryPop(out var resource) ? resource : new FrameBuffer(size);
        }
    }

    internal void Return(FrameBuffer resource) {
        lock (_gate) {
            if (!_disposed && resource.Size == _size && _free.Count < capacity)
                _free.Push(resource);
            else
                resource.Dispose();
        }
    }

    public void Dispose() {
        lock (_gate) {
            _disposed = true;
            ReleaseFree();
        }
    }

    private void ReleaseFree() {
        while (_free.TryPop(out var resource)) resource.Dispose();
    }

    internal sealed unsafe class FrameBuffer : SafeHandleZeroOrMinusOneIsInvalid {
        internal int Size { get; }
        internal nint Pixels => handle;
        internal ReadOnlySpan<byte> Span => new((void*)handle, Size);

        internal FrameBuffer(int size) : base(ownsHandle: true) {
            Size = size;
            SetHandle((nint)NativeMemory.Alloc((nuint)size));
        }

        protected override bool ReleaseHandle() {
            NativeMemory.Free((void*)handle);
            return true;
        }
    }
}
