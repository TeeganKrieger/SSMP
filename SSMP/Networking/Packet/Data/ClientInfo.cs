// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-20: Added the client's SSMP version and a packet data type that carries it

using System;
using System.Collections.Generic;
using SSMP.Api.Addon;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for the client info data.
/// </summary>
internal class ClientInfo : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <summary>
    /// The username of the client.
    /// </summary>
    public string Username { get; set; } = null!;

    /// <summary>
    /// The authentication key of the client.
    /// </summary>
    public string AuthKey { get; set; } = null!;

    /// <summary>
    /// A list of addon data of the client.
    /// </summary>
    public List<AddonData>? AddonData { get; set; }

    /// <summary>
    /// The SSMP version of the client, or null if the client did not send one (old build). Not part of this
    /// packet data's own serialization; it is filled in by the server from <see cref="ClientVersionData"/>.
    /// </summary>
    public string? SsmpVersion { get; set; }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Username);
        packet.Write(AuthKey);

        AddonData ??= [];

        var addonDataLength = (byte) System.Math.Min(byte.MaxValue, AddonData.Count);

        packet.Write(addonDataLength);

        for (var i = 0; i < addonDataLength; i++) {
            packet.Write(AddonData[i].Identifier);
            packet.Write(AddonData[i].Version);
        }
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Username = packet.ReadString();
        AuthKey = packet.ReadString();

        var addonDataLength = packet.ReadByte();

        AddonData = new List<AddonData>();

        for (var i = 0; i < addonDataLength; i++) {
            var id = packet.ReadString();
            var version = packet.ReadString();

            if (id.Length > Addon.MaxNameLength || version.Length > Addon.MaxVersionLength) {
                throw new ArgumentException("Identifier or version of addon exceeds max length");
            }

            AddonData.Add(new AddonData(id, version));
        }
    }
}

/// <summary>
/// Packet data that carries the SSMP version of the client in the connection packet.
/// </summary>
internal class ClientVersionData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <summary>
    /// The SSMP version string of the client.
    /// </summary>
    public string Version { get; set; } = "";

    /// <inheritdoc />
    public void WriteData(IPacket packet) => packet.Write(Version);

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Version = packet.ReadString();
        if (Version.Length > 128) {
            throw new ArgumentException("Version string exceeds max length");
        }
    }
}

/// <summary>
/// Addon data class denoting identifying information about an addon.
/// </summary>
internal class AddonData : IEquatable<AddonData> {
    /// <summary>
    /// The identifier of the addon (aka name).
    /// </summary>
    public string Identifier { get; }

    /// <summary>
    /// The version of the addon.
    /// </summary>
    public string Version { get; }

    public AddonData(string identifier, string version) {
        Identifier = identifier;
        Version = version;
    }

    /// <inheritdoc/>
    public bool Equals(AddonData other) {
        if (ReferenceEquals(null, other)) {
            return false;
        }

        if (ReferenceEquals(this, other)) {
            return true;
        }

        return Identifier == other.Identifier && Version == other.Version;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) {
        if (ReferenceEquals(null, obj)) {
            return false;
        }

        if (ReferenceEquals(this, obj)) {
            return true;
        }

        if (obj.GetType() != GetType()) {
            return false;
        }

        return Equals((AddonData) obj);
    }

    /// <inheritdoc/>
    public override int GetHashCode() {
        unchecked {
            return Identifier.GetHashCode() * 397 ^ Version.GetHashCode();
        }
    }
}
