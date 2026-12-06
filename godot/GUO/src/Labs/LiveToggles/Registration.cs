// SPDX-License-Identifier: BSD-2-Clause
#if GUO_LABS
namespace GUO.Labs;
internal static partial class LabsRegistration
{
    static partial void RegisterLiveToggles(Context context)
    {
        context.Command("labs", args => LiveToggles.LiveToggles.Dispatch(context.World, args));
        context.Option("Fog (Volumetrics, Britain plaza)", () => LiveToggles.LiveToggles.ToggleFog(context.World));
        context.Option("Sparks (bursts near lights)", () => LiveToggles.LiveToggles.ToggleSparks(context.World));
    }
}
#endif
