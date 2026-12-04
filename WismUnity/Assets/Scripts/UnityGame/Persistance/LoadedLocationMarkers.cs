using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Assets.Scripts.Editors;
using UnityEngine;
using Wism.Client.Data.Entities;

namespace Assets.Scripts.UnityGame.Persistance
{
    /// <summary>Scene-local presentation state. Never changes the loaded sites or rolls new rewards.</summary>
    public sealed class LoadedLocationMarkers : MonoBehaviour
    {
        private sealed class AuthoredMarker
        {
            internal LocationEntry Entry;
            internal Vector3 Position;
            internal bool Active;
        }

        private readonly List<AuthoredMarker> authored = new List<AuthoredMarker>();

        public void Align(LocationEntity[] sites, Func<int, int, Vector3> toUnity,
            Func<Vector3, Vector2Int> toGame = null)
        {
            if (sites == null || toUnity == null) throw new ArgumentNullException();
            var byName = new Dictionary<string, LocationEntity>(StringComparer.Ordinal);
            foreach (var site in sites)
            {
                if (site == null || string.IsNullOrWhiteSpace(site.LocationShortName) ||
                    byName.ContainsKey(site.LocationShortName))
                    throw new InvalidDataException("Loaded sites have missing or duplicate names.");
                byName.Add(site.LocationShortName, site);
            }
            var entries = GetComponentsInChildren<LocationEntry>(true);
            var names = new HashSet<string>(entries.Select(entry => entry.locationShortName), StringComparer.Ordinal);
            if (byName.Keys.Any(name => !names.Contains(name)))
                throw new InvalidDataException("The loaded world has a site with no scene marker.");

            // Resolve every coordinate before changing presentation. Retain the authored z and active state,
            // including markers hidden in the scene, rather than blindly enabling everything on the next load.
            var positions = new Dictionary<LocationEntry, Vector3>();
            foreach (var entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry.locationShortName))
                    throw new InvalidDataException("A scene marker has no site name.");
                if (!byName.TryGetValue(entry.locationShortName, out var site)) continue;
                var position = toGame != null &&
                    toGame(entry.transform.position) == new Vector2Int(site.X, site.Y)
                    ? entry.transform.position : toUnity(site.X, site.Y);
                if (float.IsNaN(position.x) || float.IsNaN(position.y) ||
                    float.IsInfinity(position.x) || float.IsInfinity(position.y))
                    throw new InvalidDataException("A loaded site has an invalid marker position.");
                positions.Add(entry, position);
            }
            foreach (var entry in entries)
            {
                if (authored.All(marker => marker.Entry != entry))
                    authored.Add(new AuthoredMarker { Entry = entry, Position = entry.transform.position, Active = entry.gameObject.activeSelf });
            }
            foreach (var marker in authored)
            {
                if (marker.Entry == null) continue;
                if (positions.TryGetValue(marker.Entry, out var position))
                {
                    position.z = marker.Position.z;
                    marker.Entry.transform.position = position;
                    marker.Entry.gameObject.SetActive(marker.Active);
                }
                else marker.Entry.gameObject.SetActive(false);
            }
        }
    }
}
