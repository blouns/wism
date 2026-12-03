using System;
using System.Collections.Generic;
using Assets.Scripts.CommandProcessors;
using Assets.Scripts.UI;
using NUnit.Framework;
using Wism.Client.Modules.Infos;

// Literal singular/plural ally offers. Pure presentation; no scene, RNG or world.
public sealed class AllyOfferTextTests
{
    [TestCase(1, "Demons", "Demons", "A Demon offers to join Ada")]
    [TestCase(2, "Demons", "Demons", "2 Demons offer to join Ada")]
    [TestCase(1, "ElvenArchers", "Elven Archers", "An Elven Archer offers to join Ada")]
    [TestCase(3, "Pegasus", "Pegasus", "3 Pegasi offer to join Ada")]
    [TestCase(1, "LightInfantry", "Light Infantry", "A Light Infantry unit offers to join Ada")]
    [TestCase(2, "Undead", "Undead", "2 Undead units offer to join Ada")]
    [TestCase(1, "DwarvenLegion", "Dwarven Legion", "A Dwarven Legion offers to join Ada")]
    [TestCase(1, "Demons", "Imps", "1 ally (Imps) offers to join Ada")]
    [TestCase(2, "Demons", "Imps", "2 allies (Imps) offer to join Ada")]
    [TestCase(1, "Imps", "Imps", "1 ally (Imps) offers to join Ada")]
    [TestCase(4, "Imps", "Imps", "4 allies (Imps) offer to join Ada")]
    public void JoinHero_IsLiteralAndAgrees(int count, string shortName, string displayName, string expected)
    {
        Assert.That(AllyOfferText.JoinHero(count, shortName, displayName, "Ada"), Is.EqualTo(expected));
    }

    [TestCase(1, "Demons", "Demons", "A Demon has offered to join your party!")]
    [TestCase(2, "Demons", "Demons", "2 Demons have offered to join your party!")]
    [TestCase(1, "Dragons", "Dragons", "A Dragon has offered to join your party!")]
    [TestCase(2, "Dragons", "Dragons", "2 Dragons have offered to join your party!")]
    [TestCase(1, "Wizards", "Sorcerers", "1 ally (Sorcerers) has offered to join your party!")]
    public void JoinParty_IsLiteralAndAgrees(int count, string shortName, string displayName, string expected)
    {
        Assert.That(AllyOfferText.JoinParty(count, shortName, displayName), Is.EqualTo(expected));
        Assert.That(AllyOfferText.JoinParty(count, shortName, displayName), Does.Not.StartWith("A " + displayName + " "),
            "Never 'A Demons'.");
    }

    [Test]
    public void HireNotice_MixedKindsStayNeutral()
    {
        var allies = new List<ArmyInfo>
        {
            new ArmyInfo { ShortName = "Demons", DisplayName = "Demons" },
            new ArmyInfo { ShortName = "Devils", DisplayName = "Devils" }
        };
        Assert.That(HireHeroProcessor.AllyNotice(allies, "Ada"), Is.EqualTo("2 allies offer to join Ada"));
        allies[1] = new ArmyInfo { ShortName = "Demons", DisplayName = "Demons" };
        Assert.That(HireHeroProcessor.AllyNotice(allies, "Ada"), Is.EqualTo("2 Demons offer to join Ada"));
    }

    [Test]
    public void InvalidInputsAreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AllyOfferText.JoinHero(0, "Demons", "Demons", "Ada"));
        Assert.Throws<ArgumentException>(() => AllyOfferText.JoinHero(1, "Demons", " ", "Ada"));
        Assert.Throws<ArgumentException>(() => AllyOfferText.JoinHero(1, "Demons", "Demons", ""));
    }
}
