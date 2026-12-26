// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// A quiet aura that shows by itself how far the carried cocoon is filled. It is held on its carrier by
/// <see cref="AuraAnchor"/> and draws after that, so after everything that moves or animates her in the frame.
/// </summary>
internal abstract class ProgressAura : MonoBehaviour {
    protected const float Step = 0.001f;

    public float Fill, Strength = 1f, Size = 1f, Thick = 1f, Rim = 1f;
    public bool Full;
    public Color Carry = Color.black, Whole = Color.white;

    protected Transform Carrier = null!;
    protected Renderer Look = null!;

    public static bool Is(string name) => name is "threads-loose" or "outline-fill";

    public virtual void Make(Renderer look, Transform carrier) {
        Look = look;
        Carrier = carrier;
    }

    protected GameObject Part(string name, float depth, Mesh mesh, Material material) {
        var part = new GameObject(name) { layer = Look.gameObject.layer == 2 ? 0 : Look.gameObject.layer };
        part.transform.SetParent(transform, false);
        part.transform.localPosition = new Vector3(0f, 0f, depth);
        part.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = part.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.sortingLayerID = Look.sortingLayerID;
        renderer.sortingOrder = Look.sortingOrder;
        return part;
    }
}
