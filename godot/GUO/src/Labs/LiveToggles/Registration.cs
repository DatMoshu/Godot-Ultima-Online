// SPDX-License-Identifier: BSD-2-Clause
#if GUO_LABS
namespace GUO.Labs;
internal static partial class LabsRegistration
{
    static partial void RegisterLiveToggles(Context context)
    {
        // CommandManager passes the command name as args[0] (SystemChatControl: Execute(tt[0], tt)).
        context.Command("labs", args => LiveToggles.LiveToggles.Dispatch(context.World, args.Length > 0 ? args[1..] : args));
        context.Option("Fog (Volumetrics, Britain plaza)", () => LiveToggles.LiveToggles.ToggleFog(context.World));
        context.Option("Sparks (bursts near lights)", () => LiveToggles.LiveToggles.ToggleSparks(context.World));
    }
}
#endif
