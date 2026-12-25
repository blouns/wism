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


            List<Army> attackingArmies = new List<Army>(attackers);
            attackingArmies.Sort(new ByArmyBattleOrder(targetTile));
            this.attackerPanelObjects = CreateArmyPanelObjects(attackingArmies, this.AttackerPrefab, this.AttackerPrefab.transform.position);

            if (defenders.Count > 0)
            {
                List<Army> defendingArmies = new List<Army>(defenders);
                defendingArmies.Sort(new ByArmyBattleOrder(targetTile));
                this.defenderPanelObjects = CreateArmyPanelObjects(defendingArmies, this.DefenderPrefab, this.DefenderPrefab.transform.position);
            }

            this.gameObject.SetActive(true);
        }

        private Dictionary<Army, GameObject> CreateArmyPanelObjects(List<Army> armies, GameObject prefab, Vector3 position)
        {
            Dictionary<Army, GameObject> armyObject = new Dictionary<Army, GameObject>();
            for (int i = 0; i < armies.Count; i++)
            {
                // Create the GO for the panel            
                GameObject armyGo = Instantiate<GameObject>(prefab, position, Quaternion.identity, this.gameObject.transform);
                this.battleObjects.Add(armyGo);

                // Replace image with army kind
                ReplaceImage(armies[i], armyGo);

                // Calculate attacker rendering position based on number of armies
                armyGo.transform.position = GetArmyPanelPosition(armies, position, i, armyGo);

                armyGo.SetActive(true);
                armyObject.Add(armies[i], armyGo);
            }

            return armyObject;
        }

        private Vector3 GetArmyPanelPosition(List<Army> armies, Vector3 position, int index, GameObject armyGo)
        {
            const float xArmySize = 60f;
            const float xOffset = 0.0f;

            index = armies.Count - index; // Reverse the order to draw left-to-right
            float xTotal = xArmySize * armies.Count;
            float xShifted = (xArmySize * index) - (xTotal / 2) + xOffset;
            return new Vector3(position.x - xShifted, position.y);
        }

        private void ReplaceImage(Army army, GameObject armyGo)
        {
            GameObject armyKind = this.armyManager.FindGameObjectKind(army);
            SpriteRenderer spriteRenderer = armyKind.GetComponent<SpriteRenderer>();
            Image image = armyGo.GetComponent<Image>();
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
                var position = armyObject.transform.position;
                var killed = Instantiate(this.KilledPrefab, position, Quaternion.identity, this.transform);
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
