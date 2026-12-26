// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using SSMP.Util;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client;

/// <summary>
/// Hornet's face as the game's map shows where she is, drawn from the running game.
/// </summary>
internal static class HornetFace {
    private const int Size = 128;

    private static byte[]? _png;

    /// <summary>
    /// Send the server the part of the picture it asks for.
    /// </summary>
    public static void Answer(NetClient netClient, PictureRequest request) {
        try {
            _png ??= Png();
        } catch (Exception e) {
            Logger.Warn($"Could not draw the picture for the web page:\n{e}");
        }

        var all = _png is { Length: <= PicturePart.MaxTotal } ? _png : [];
        var offset = Mathf.Clamp(request.Offset, 0, all.Length);
        var data = new byte[Mathf.Min(PicturePart.MaxLength, all.Length - offset)];
        Array.Copy(all, offset, data, 0, data.Length);
        netClient.UpdateManager.SetPacketData(
            ServerUpdatePacketId.PicturePart,
            new PicturePart { Total = all.Length, Offset = offset, Data = data }
        );
        if (offset == 0) TestEventLog.Log("web_picture_sent", ("bytes", all.Length));
    }

    /// <summary>The game's sprite, null as long as there is no map.</summary>
    public static tk2dSpriteDefinition? Find() {
        var gameManager = global::GameManager.instance;
        var map = gameManager ? gameManager.gameMap : null;
        var icon = map ? map!.compassIcon : null;
        return icon == null ? null : icon.GetComponentsInChildren<tk2dBaseSprite>(true)
            .Select(s => s.GetCurrentSpriteDef()).FirstOrDefault(d => d?.positions?.Length > 0);
    }

    /// <summary>
    /// A sprite from one of the game's own sprite format. It can lie turned in its atlas, so it is drawn, not cut out.
    /// </summary>
    public static Texture2D? Draw(tk2dSpriteDefinition definition, Color background) {
        var material = definition.materialInst != null ? definition.materialInst : definition.material;
        if (material == null) return null;

        var bounds = new Bounds(definition.positions[0], Vector3.zero);
        foreach (var position in definition.positions) bounds.Encapsulate(position);
        var side = Mathf.Max(bounds.size.x, bounds.size.y);
        if (side <= 0f) return null;

        var target = RenderTexture.GetTemporary(Size, Size, 0, RenderTextureFormat.ARGB32);
        var before = RenderTexture.active;
        try {
            RenderTexture.active = target;
            GL.Clear(true, true, background);
            GL.PushMatrix();
            GL.LoadOrtho();
            material.SetPass(0);
            GL.Begin(GL.TRIANGLES);
            GL.Color(Color.white);
            foreach (var index in definition.indices) {
                var at = (definition.positions[index] - bounds.center) / side;
                GL.TexCoord(definition.uvs[index]);
                GL.Vertex3(at.x + 0.5f, at.y + 0.5f, 0f);
            }

            GL.End();
            GL.PopMatrix();

            var texture = new Texture2D(Size, Size, TextureFormat.ARGB32, false) { name = "SSMP Hornet" };
            texture.ReadPixels(new Rect(0f, 0f, Size, Size), 0, 0);
            texture.Apply();
            return texture;
        } finally {
            RenderTexture.active = before;
            RenderTexture.ReleaseTemporary(target);
        }
    }

    /// <summary>
    /// How much shows through is found by drawing it on black and on white, whatever way the game's material blends.
    /// </summary>
    private static byte[]? Png() {
        if (Find() is not { } definition) return null;

        var onBlack = Draw(definition, Color.black);
        var onWhite = Draw(definition, Color.white);
        if (onBlack == null || onWhite == null) return null;

        var dark = onBlack.GetPixels32();
        var light = onWhite.GetPixels32();
        for (var i = 0; i < dark.Length; i++) {
            var alpha = 255 - Mathf.Clamp(light[i].g - dark[i].g, 0, 255);
            byte Whole(byte value) => (byte) (alpha == 0 ? 0 : Mathf.Min(255, value * 255 / alpha));
            dark[i] = new Color32(Whole(dark[i].r), Whole(dark[i].g), Whole(dark[i].b), (byte) alpha);
        }

        onBlack.SetPixels32(dark);
        onBlack.Apply();
        var png = onBlack.EncodeToPNG();
        Object.Destroy(onBlack);
        Object.Destroy(onWhite);
        // An empty picture is none
        return dark.Any(pixel => pixel.a > 128) ? png : null;
    }
}
