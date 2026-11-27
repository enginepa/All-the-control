using System.Media;

namespace ATC.App.Services;

public static class SoundAlertService
{
    public static void PlayAlert(bool urgent = false)
    {
        try
        {
            if (urgent)
            {
                SystemSounds.Exclamation.Play();
            }
            else
            {
                SystemSounds.Asterisk.Play();
            }
        }
        catch
        {
            // Ignore audio device absence.
        }
    }
}
