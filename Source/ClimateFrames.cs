using System.Threading;
using System.Windows.Media.Imaging;

namespace SunWindStudy;

internal readonly record struct ClimateInput(ShadowKey? Shadow, SectionLightKey? Section);
internal sealed record ClimateFrame(ClimateInput Input, BitmapSource Shadow, SectionData Section, Receiver[] Sunlit);

internal sealed class ClimateFrames(StudyState study)
{
    private ShadowKey? shadowKey;
    private BitmapSource shadow;
    private SectionKey? sectionKey;
    private SectionData section;
    private SectionLightKey? lightKey;
    private Receiver[] light;

    // Called by a single worker. Keep last completed values even when a newer request cancels this frame.
    public ClimateFrame Calculate(ClimateInput input, CancellationToken token)
    {
        if (input.Shadow is { } sh && shadowKey != sh)
        {
            shadow = study.Shadow(sh, token);
            shadowKey = sh;
        }
        if (input.Section is { } cut)
        {
            if (sectionKey != cut.Section)
            {
                section = study.Section(cut.Section, token);
                sectionKey = cut.Section;
                lightKey = null;
            }
            if (lightKey != cut)
            {
                light = study.Sunlit(section, cut, token);
                lightKey = cut;
            }
        }
        return new ClimateFrame(input, input.Shadow.HasValue ? shadow : null,
            input.Section.HasValue ? section : null, input.Section.HasValue ? light : null);
    }
}
