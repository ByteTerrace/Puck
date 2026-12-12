using Puck.Abstractions.Collections;
using Puck.Hosting;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

// One recorder's screen array. Decisions acquire every live lease in pass order. Emission writes only
// the slot's changed descriptors, even when several passes emit on different workers. A native handle
// can be reused after retirement, so only a known publication of that very view can spare the write.
internal sealed class SdfScreenBindings {
    private readonly record struct Image(nint Handle, ReferenceRevision Publication);

    private struct Slot {
        public Image[] Images;
        public UInt128 Live;
        public SdfWorldTables? Tables;
        public nint Set;
    }

    private readonly Image[] m_images = new Image[SdfWorldTables.MaxScreenSurfaces];
    private readonly Slot[] m_slots;
    private UInt128 m_live;

    public SdfScreenBindings(int slots) {
        m_slots = new Slot[slots];
        foreach (ref var slot in m_slots.AsSpan()) { slot.Images = new Image[SdfWorldTables.MaxScreenSurfaces]; }
    }

    public void Take(SdfWorldResidency residency, int view, UInt128 shown, SdfWorldTables tables, in RenderGraphPackageRecording recording) {
        var live = UInt128.Zero;

        foreach (var slot in BitWords.Members(mask: shown)) {
            var handle = residency.ScreenImage(view: view, screen: tables.ScreenOfSlot(slot: slot), reads: recording.Reads,
                latch: recording.Latch, leases: recording.Leases, publication: out var publication);

            if (handle == 0) { continue; }
            m_images[slot] = new Image(handle, publication);
            live |= BitWords.Bit(index: slot);
        }
        foreach (var slot in BitWords.Members(mask: (m_live & ~live))) { m_images[slot] = default; }
        m_live = live;
    }

    public static void Fill(SdfWorldTables tables, uint binding, nint set) {
        var filler = tables.SampledFiller.ImageViewHandle;

        for (var screen = 0; screen < SdfWorldTables.MaxScreenSurfaces; screen++) {
            tables.Bindings.WriteSampledImage(arrayElement: (uint)screen, binding: binding, descriptorSetHandle: set, imageViewHandle: filler);
        }
    }

    public UInt128 Write(int slot, SdfWorldTables tables, uint binding, nint set) {
        ref var held = ref m_slots[slot];

        if (!ReferenceEquals(held.Tables, tables) || (held.Set != set)) {
            Fill(tables: tables, binding: binding, set: set);
            Array.Clear(held.Images);
            held.Live = UInt128.Zero;
            held.Tables = tables;
            held.Set = set;
        }
        foreach (var screen in BitWords.Members(mask: (held.Live | m_live))) {
            ref readonly var image = ref m_images[screen];
            ref var previous = ref held.Images[screen];

            if (image.Publication.IsPublished() && (previous == image)) { continue; }
            var handle = ((image.Handle != 0) ? image.Handle : tables.SampledFiller.ImageViewHandle);

            tables.Bindings.WriteSampledImage(arrayElement: (uint)screen, binding: binding, descriptorSetHandle: set, imageViewHandle: handle);
            previous = image;
        }
        held.Live = m_live;
        return m_live;
    }
}
