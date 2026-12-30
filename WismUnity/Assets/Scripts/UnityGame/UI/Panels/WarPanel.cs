using Assets.Scripts.Managers;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Wism.Client.Comparers;
using Wism.Client.Core;
using Wism.Client.MapObjects;

namespace Assets.Scripts.UI
{
    public class WarPanel : MonoBehaviour
    {
        public GameObject KilledPrefab;
        public GameObject AttackerPrefab;
        public GameObject DefenderPrefab;

        private Dictionary<Army, GameObject> attackerPanelObjects = new Dictionary<Army, GameObject>();
        private Dictionary<Army, GameObject> defenderPanelObjects = new Dictionary<Army, GameObject>();
        private readonly List<GameObject> battleObjects = new List<GameObject>();
        private ArmyManager armyManager;

        public void Initialize(List<Army> attackers, List<Army> defenders, Tile targetTile)
        {
            if (attackers is null)
            {
                throw new ArgumentNullException(nameof(attackers));
            }

            if (defenders is null)
            {
                throw new ArgumentNullException(nameof(defenders));
            }

            if (targetTile is null)
            {
                throw new ArgumentNullException(nameof(targetTile));
            }

            Teardown();

            if (defenders.Count == 0 &&
                targetTile.HasCity())
            {
                // Defenseless city
                if (this.defenderPanelObjects != null)
                {
                    this.defenderPanelObjects.Clear();
                }
            }

            this.armyManager = GameObject.FindGameObjectWithTag("UnityManager")
                .GetComponent<ArmyManager>();


            // A city may defend with several full stacks. Use the same scale for both armies.
            var rows = Math.Max(1, (Math.Max(attackers.Count, defenders.Count) + Columns - 1) / Columns);
            List<Army> attackingArmies = new List<Army>(attackers);
            attackingArmies.Sort(new ByArmyBattleOrder(targetTile));
            this.attackerPanelObjects = CreateArmyPanelObjects(attackingArmies, this.AttackerPrefab, true, rows);

            if (defenders.Count > 0)
            {
                List<Army> defendingArmies = new List<Army>(defenders);
                defendingArmies.Sort(new ByArmyBattleOrder(targetTile));
                this.defenderPanelObjects = CreateArmyPanelObjects(defendingArmies, this.DefenderPrefab, false, rows);
            }

            this.gameObject.SetActive(true);
        }

        private Dictionary<Army, GameObject> CreateArmyPanelObjects(List<Army> armies, GameObject prefab, bool attacker, int rows)
        {
            Dictionary<Army, GameObject> armyObject = new Dictionary<Army, GameObject>();
            for (int i = 0; i < armies.Count; i++)
            {
                // Create the GO for the panel            
                GameObject armyGo = Instantiate(prefab, transform, false);
                this.battleObjects.Add(armyGo);

                // Replace image with army kind
                ReplaceImage(armies[i], armyGo);

                var slot = FormationSlot(((RectTransform)transform).rect.size, armies.Count, i, attacker, rows);
                SetSlot((RectTransform)armyGo.transform, slot.center, slot.size);

                armyGo.SetActive(true);
                armyObject.Add(armies[i], armyGo);
            }

            return armyObject;
        }

        private const int Columns = 8;

        // Local canvas coordinates, relative to the panel center. Casualties leave gaps.
        public static Rect FormationSlot(Vector2 panel, int count, int index, bool attacker, int rows)
        {
            int row = index / Columns;
            int onRow = Math.Min(Columns, count - row * Columns);
            float pitch = panel.x * 0.11f;
            float step = panel.y * Mathf.Min(0.18f, 0.40f / rows);
            float size = Mathf.Min(pitch * 0.92f, step * 0.92f);
            float x = (index % Columns - (onRow - 1) * 0.5f) * pitch;
            float y = (panel.y * 0.42f - (row + 0.5f) * step) * (attacker ? -1f : 1f);
            return new Rect(x - size / 2f, y - size / 2f, size, size);
        }

        private static void SetSlot(RectTransform rect, Vector2 center, Vector2 size)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.localScale = Vector3.one;
            rect.sizeDelta = size;
            rect.anchoredPosition3D = new Vector3(center.x, center.y, 0f);
        }

        private void ReplaceImage(Army army, GameObject armyGo)
        {
            GameObject armyKind = this.armyManager.FindGameObjectKind(army);
            SpriteRenderer spriteRenderer = armyKind.GetComponent<SpriteRenderer>();
            Image image = armyGo.GetComponent<Image>();
            image.preserveAspect = true;
            image.sprite = ArmyManager.ResolveSprite(army.Clan, army.ShortName, spriteRenderer.sprite);
        }

        public void Teardown()
        {
            this.gameObject.SetActive(false);

            // Defeated armies leave the dictionaries before their delayed destruction.
            // Own every clone so closing the panel also clears pending casualties.
            foreach (GameObject go in this.battleObjects)
            {
                if (go != null) Destroy(go);
            }
            this.battleObjects.Clear();
            this.attackerPanelObjects.Clear();
            this.defenderPanelObjects.Clear();
        }

        public void UpdateBattle()
        {
            ShowCasualties(this.attackerPanelObjects);
            ShowCasualties(this.defenderPanelObjects);
        }

        private void ShowCasualties(Dictionary<Army, GameObject> roster)
        {
            // Combat can reorder the surviving force. Only actual deaths belong in the display.
            var casualties = new List<Army>();
            foreach (var entry in roster)
            {
                if (entry.Key.IsDead) casualties.Add(entry.Key);
            }

            foreach (var casualty in casualties)
            {
                var armyObject = roster[casualty];
                var slot = (RectTransform)armyObject.transform;
                var killed = Instantiate(this.KilledPrefab, transform, false);
                SetSlot((RectTransform)killed.transform, slot.anchoredPosition, slot.sizeDelta);
                killed.GetComponent<Image>().preserveAspect = true;
                this.battleObjects.Add(killed);
                killed.SetActive(true);

                var duration = GameObject.FindGameObjectWithTag("UnityManager")
                    .GetComponent<UnityManager>().GameManager.WarTime;
                Destroy(killed, duration);
                Destroy(armyObject, duration);
                roster.Remove(casualty);
            }
        }
    }
}
