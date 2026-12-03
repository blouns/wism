using Assets.Scripts.UI;
using System;
using UnityEngine;
using Wism.Client.Core.Boons;
using Wism.Client.MapObjects;

namespace Assets.Scripts.CommandProcessors
{
    public class AlliesBoonIdentifier : IBoonIdentifier
    {
        public bool CanIdentify(IBoon boon)
        {
            return boon is AlliesBoon;
        }

        public void Identify(IBoon boon)
        {
            if (!CanIdentify(boon))
            {
                throw new ArgumentException("Cannot identify " + boon);
            }

            var armies = (Army[])boon.Result;
            if (armies.Length > 0)
            {
                bool sameKind = true;
                for (int i = 1; i < armies.Length; i++)
                    sameKind &= armies[i].ShortName == armies[0].ShortName;
                ShowNotification(sameKind
                    ? AllyOfferText.JoinParty(armies.Length, armies[0].ShortName, armies[0].KindName)
                    : armies.Length + " allies have offered to join your party!");
            }
            else
            {
                throw new ArgumentException("No armies found in the AlliesBoon");
            }
        }

        private static void ShowNotification(string message)
        {
            var messageBox = GameObject.FindGameObjectWithTag("NotificationBox")
                .GetComponent<NotificationBox>();
            messageBox.Notify(message);
        }
    }
}
