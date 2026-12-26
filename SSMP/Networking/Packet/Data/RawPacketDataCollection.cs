// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-22: Class made abstract with a method to create an empty collection of the same type

using System.Collections.Generic;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Non-generic version of packet data collection.
/// </summary>
public abstract class RawPacketDataCollection {
    /// <summary>
    /// Whether this collection should be treated as reliable.
    /// </summary>
    public bool IsReliable {
        get {
            foreach (var dataInstance in DataInstances) {
                if (dataInstance.IsReliable) {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Whether the data in this collection should be dropped if newer data is already received.
    /// </summary>
    public bool DropReliableDataIfNewerExists {
        get {
            foreach (var dataInstance in DataInstances) {
                if (dataInstance.DropReliableDataIfNewerExists) {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// A list of packet data instances in this collection.
    /// </summary>
    public List<IPacketData> DataInstances { get; }

    /// <summary>
    /// Construct the data collection.
    /// </summary>
    /// <summary>An empty collection of the same type.</summary>
    public abstract RawPacketDataCollection CreateEmpty();

    protected RawPacketDataCollection() {
        DataInstances = new List<IPacketData>();
    }
}
