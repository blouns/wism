using System;
using System.IO;
using Assets.Scripts.Editors;
using Assets.Scripts.UnityGame.Persistance;
using Newtonsoft.Json;
using NUnit.Framework;
using UnityEngine;
using Wism.Client.Data.Entities;

public sealed class SupportedSaveMarkerTests
{
    [Test]
    public void SupportedSaveMarkers_PositionAndOrphanHideRestore_WithoutInventingSites()
    {
        var root = new GameObject("MarkerAlignmentProof");
        try
        {
            var site = Marker(root, "TempleofIris", new Vector3(22, 89, -4));
            var orphan = Marker(root, "Monolyth", new Vector3(94, 33, -7));
            var hidden = Marker(root, "HiddenSite", new Vector3(10, 11, -9));
            hidden.gameObject.SetActive(false);
            var alignment = root.AddComponent<LoadedLocationMarkers>();
            var loaded = new[] { new LocationEntity { LocationShortName = "TempleofIris", X = 45, Y = 125, Searched = true } };
            var before = JsonConvert.SerializeObject(loaded);
            alignment.Align(loaded, (x, y) => new Vector3(x, y, 100));
            Assert.That(site.transform.position, Is.EqualTo(new Vector3(45, 125, -4)));
            Assert.That(orphan.gameObject.activeSelf, Is.False);
            Assert.That(JsonConvert.SerializeObject(loaded), Is.EqualTo(before));

            alignment.Align(new[]
            {
                new LocationEntity { LocationShortName = "TempleofIris", X = 22, Y = 89 },
                new LocationEntity { LocationShortName = "Monolyth", X = 80, Y = 90 },
                new LocationEntity { LocationShortName = "HiddenSite", X = 10, Y = 11 }
            }, (x, y) => new Vector3(x, y, 100));
            Assert.That(site.transform.position, Is.EqualTo(new Vector3(22, 89, -4)));
            Assert.That(orphan.transform.position, Is.EqualTo(new Vector3(80, 90, -7)));
            Assert.That(orphan.gameObject.activeSelf, Is.True, "Only the marker hidden by alignment is restored.");
            Assert.That(hidden.gameObject.activeSelf, Is.False, "An authored hidden marker stays hidden.");
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }

    [Test]
    public void SupportedSaveMarkers_InvalidAlignmentLeavesPresentationUntouched()
    {
        var root = new GameObject("MarkerAlignmentProof");
        try
        {
            var site = Marker(root, "TempleofIris", new Vector3(22, 89, -4));
            var orphan = Marker(root, "Monolyth", new Vector3(94, 33, -7));
            var alignment = root.AddComponent<LoadedLocationMarkers>();
            Assert.Throws<InvalidDataException>(() => alignment.Align(new[]
            {
                new LocationEntity { LocationShortName = "TempleofIris", X = 1, Y = 2 },
                new LocationEntity { LocationShortName = "UnknownSite", X = 3, Y = 4 }
            }, (x, y) => new Vector3(x, y)));
            Assert.That(site.transform.position, Is.EqualTo(new Vector3(22, 89, -4)));
            Assert.That(orphan.gameObject.activeSelf, Is.True);
            Assert.Throws<InvalidDataException>(() => alignment.Align(new[]
            {
                new LocationEntity { LocationShortName = "TempleofIris", X = 1, Y = 2 }
            }, (x, y) => new Vector3(float.NaN, y)));
            Assert.That(orphan.gameObject.activeSelf, Is.True);
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }

    [Test]
    public void SupportedSaveMarkers_CurrentCellPreservesAuthoredOffset()
    {
        var root = new GameObject("MarkerAlignmentProof");
        try
        {
            var site = Marker(root, "TempleofIris", new Vector3(22.25f, 89.25f, -4));
            root.AddComponent<LoadedLocationMarkers>().Align(new[]
            {
                new LocationEntity { LocationShortName = "TempleofIris", X = 22, Y = 89 }
            }, (x, y) => new Vector3(x, y),
                position => new Vector2Int(Mathf.FloorToInt(position.x), Mathf.FloorToInt(position.y)));
            Assert.That(site.transform.position, Is.EqualTo(new Vector3(22.25f, 89.25f, -4)));
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }

    [Test]
    public void SupportedSaveMarkers_NewSceneContainerHasNoPreviousLoadState()
    {
        var root = new GameObject("MarkerAlignmentProof");
        try
        {
            Marker(root, "TempleofIris", new Vector3(22, 89, -4));
            var orphan = Marker(root, "Monolyth", new Vector3(94, 33, -7));
            root.AddComponent<LoadedLocationMarkers>().Align(new[]
            {
                new LocationEntity { LocationShortName = "TempleofIris", X = 45, Y = 125 }
            }, (x, y) => new Vector3(x, y));
            Assert.That(orphan.gameObject.activeSelf, Is.False);
            UnityEngine.Object.DestroyImmediate(root);
            root = new GameObject("MarkerAlignmentProof");
            var fresh = Marker(root, "Monolyth", new Vector3(94, 33, -7));
            Assert.That(root.GetComponent<LoadedLocationMarkers>(), Is.Null);
            Assert.That(fresh.transform.position, Is.EqualTo(new Vector3(94, 33, -7)));
            Assert.That(fresh.gameObject.activeSelf, Is.True);
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }

    private static LocationEntry Marker(GameObject root, string name, Vector3 position)
    {
        var go = new GameObject(name);
        go.transform.SetParent(root.transform, false);
        go.transform.position = position;
        var marker = go.AddComponent<LocationEntry>();
        marker.locationShortName = name;
        return marker;
    }
}
