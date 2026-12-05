using System;
using System.Collections.Generic;

namespace CodeBrix.WebGpu.Graphics.Models;

/// <summary>
/// The textures a material's slots sample instead of the model's own (<see cref="ModelRenderer.SetMaterialTextureOverride" />),
/// and the bind groups kept for such combinations - the least recently used goes beyond
/// <see cref="PbrData.KeptOverrideGroups" />, so going round a flipbook's frames makes no new groups. Generic in the
/// view and group types so the bookkeeping is tested without a GPU (the WebPlatform graphics crate's
/// material_textures.rs).
/// </summary>
/// <typeparam name="TView">What a slot samples (a texture).</typeparam>
/// <typeparam name="TGroup">A bind group.</typeparam>
internal sealed class MaterialTextureOverrides<TView, TGroup>
    where TView : class
{
    private readonly TView[] slots = new TView[PbrData.SlotCount];
    private readonly List<(TView[] Slots, TGroup Group)> kept = new List<(TView[], TGroup)>();

    /// <summary>The groups kept.</summary>
    public int KeptCount => kept.Count;

    /// <summary>True when no slot is overridden (the material's own group applies).</summary>
    public bool IsEmpty
    {
        get
        {
            foreach (TView view in slots)
            {
                if (view != null) return false;
            }

            return true;
        }
    }

    /// <summary>What slot <paramref name="number" /> samples instead of the model's texture, or null for the model's own.</summary>
    /// <param name="number">The slot number.</param>
    /// <returns>The view, or null.</returns>
    public TView Slot(int number) => slots[number];

    /// <summary>The overriding views of every slot (null: the model's own), as they are now.</summary>
    public ReadOnlySpan<TView> Slots => slots;

    /// <summary>Sets what slot <paramref name="number" /> samples (null: the model's own texture again).</summary>
    /// <param name="number">The slot number.</param>
    /// <param name="view">The view, or null.</param>
    public void Set(int number, TView view) => slots[number] = view;

    /// <summary>The kept group of the slots as they are now, made the most recently used.</summary>
    /// <param name="group">The group.</param>
    /// <returns>False when this combination has no group yet (or no slot is overridden).</returns>
    public bool TryFind(out TGroup group)
    {
        for (int index = 0; index < kept.Count; index++)
        {
            if (!SameSlots(kept[index].Slots))
            {
                continue;
            }

            (TView[] Slots, TGroup Group) entry = kept[index];
            kept.RemoveAt(index);
            kept.Add(entry);
            group = entry.Group;
            return true;
        }

        group = default;
        return false;
    }

    /// <summary>Keeps a new group for the slots as they are now; the least recently used one goes beyond the limit.</summary>
    /// <param name="group">The group.</param>
    /// <param name="dropped">The group that went, when one did.</param>
    /// <returns>True when a group was dropped (the caller releases it).</returns>
    public bool Keep(TGroup group, out TGroup dropped)
    {
        bool drop = kept.Count >= PbrData.KeptOverrideGroups;
        dropped = drop ? kept[0].Group : default;
        if (drop) kept.RemoveAt(0);
        kept.Add(((TView[])slots.Clone(), group));
        return drop;
    }

    /// <summary>Every kept group (to release them).</summary>
    /// <returns>The groups.</returns>
    public IEnumerable<TGroup> KeptGroups()
    {
        foreach ((TView[] _, TGroup group) in kept) yield return group;
    }

    private bool SameSlots(TView[] other)
    {
        for (int index = 0; index < slots.Length; index++)
        {
            if (!ReferenceEquals(slots[index], other[index]) && !Equals(slots[index], other[index])) return false;
        }

        return true;
    }
}
