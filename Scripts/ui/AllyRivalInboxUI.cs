using DealOrForce.Simulation;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private void ShowRivalRequest(PlayerLetter item)
    {
        var relation = CampaignDiplomacy.Peek(_campaign, _dealAnswerSeat, item.From);
        RequestLine(AllyRivalShift.Line(_campaign, relation));
        RequestChoices(item, Tr("End the partnership"), Tr("Keep the partnership"), confirmYes: true);
    }
}
