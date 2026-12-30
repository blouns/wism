using Wism.Client.Commands.Locations;

namespace Assets.Scripts.CommandProcessors
{
    public class SageGoldStage : LocationCutsceneStage
    {
        public SageGoldStage(SearchLocationCommand command)
            : base(command)
        {
        }

        protected override SceneResult ActionInternal()
        {
            var sageCommand = (SearchSageCommand)this.Command;
            if (sageCommand.Gold > 0)
            {
                Notify($"...worth {sageCommand.Gold} gp!  [Space]");
                return ContinueOnKeyPress();
            }
            else
            {
                return SceneResult.Continue;
            }
        }
    }
}
