// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-24: event raised when the list changes; list loaded from the folder it is written to

using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Server.Auth;

/// <summary>
/// Generic authentication list containing a set of authentication keys.
/// </summary>
internal class AuthKeyList {
    /// <summary>
    /// The name of the file that stores the keys.
    /// </summary>
    protected string? FileName { get; set; }

    /// <summary>
    /// Set of approved authentication keys.
    /// </summary>
    [JsonProperty("approved")] private readonly HashSet<string> _approved;

    /// <summary>Raised after a key was added or removed.</summary>
    public event Action? Changed;

    /// <summary>
    /// Construct the auth key list.
    /// </summary>
    protected AuthKeyList() {
        _approved = new HashSet<string>();
    }

    /// <summary>
    /// Whether a given key is contained in this list.
    /// </summary>
    /// <param name="authKey">The authentication key to check.</param>
    /// <returns>true if the key is contained in this list, false otherwise.</returns>
    public bool Contains(string authKey) {
        return _approved.Contains(authKey);
    }

    /// <summary>
    /// Add the given auth key to the list.
    /// </summary>
    /// <param name="authKey">The authentication key to add.</param>
    /// <returns>True if the key was added, false if it was already present.</returns>
    public bool Add(string authKey) {
        if (!_approved.Add(authKey)) {
            return false;
        }

        WriteToFile();
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Remove the given auth key from the list.
    /// </summary>
    /// <param name="authKey">The authentication key to remove.</param>
    /// <returns>True if the key was removed, false if it was not present.</returns>
    public bool Remove(string authKey) {
        if (!_approved.Remove(authKey)) {
            return false;
        }

        WriteToFile();
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Remove all authentication keys from the list.
    /// </summary>
    public void Clear() {
        _approved.Clear();

        WriteToFile();
        Changed?.Invoke();
    }

    /// <summary>
    /// Write this authentication key list to a file.
    /// </summary>
    protected void WriteToFile() {
        if (FileName == null) {
            Logger.Error("Could not write auth key list to file, because file name is null");
            return;
        }
        
        FileUtil.WriteObjectToJsonFile(
            this,
            Path.Combine(FileUtil.GetCurrentPath(), FileName)
        );
    }

    /// <summary>
    /// Load an auth key list form file with the given path. Create a new
    /// instance if the path does not point to an existing file.
    /// </summary>
    /// <param name="fileName">The name of the file to load.</param>
    /// <returns>The loaded or fresh instance of the class.</returns>
    public static AuthKeyList LoadFromFile(string fileName) {
        return LoadFromFile(
            () => new AuthKeyList { FileName = fileName },
            fileName
        );
    }

    /// <summary>
    /// Load a class extending AuthKeyList from file with the given path. Create a new instance
    /// if the path does not point to an existing file. This will call the given function to
    /// instantiate it.
    /// </summary>
    /// <param name="instantiator">The function instantiating a new instance.</param>
    /// <param name="fileName">The name of the file to load.</param>
    /// <typeparam name="T">The type of the auth key list.</typeparam>
    /// <returns>The loaded or fresh instance of the class.</returns>
    protected static T LoadFromFile<T>(Func<T> instantiator, string fileName) where T : AuthKeyList {
        // Where it is written, not the folder the program was started from: otherwise every start empties the list
        var path = Path.Combine(FileUtil.GetCurrentPath(), fileName);
        if (File.Exists(path)) {
            var loaded = FileUtil.LoadObjectFromJsonFile<T>(path);

            if (loaded != null) {
                loaded.FileName = fileName;
                return loaded;
            }
        }

        var authKeyList = instantiator.Invoke();
        authKeyList.WriteToFile();
        return authKeyList;
    }
}
