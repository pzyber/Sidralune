namespace Sidralune.Devices.Native.ToupTek
{
    // The makers that sell ToupTek's cameras under their own names. Each ships ToupTek's SDK renamed, with its own DLL
    // and function names, and that DLL only finds the maker's own cameras; the cameras then work as ToupTek's do.

    /// <summary>Altair Astro's cameras through altaircam.dll.</summary>
    public class AltairProvider : ToupcamProvider { public AltairProvider() : base("Altair", "altair", "altaircam.dll", "Altaircam_", "Altair") { } }

    /// <summary>Omegon's cameras through omegonprocam.dll.</summary>
    public class OmegonProvider : ToupcamProvider { public OmegonProvider() : base("Omegon", "omegon", "omegonprocam.dll", "Omegonprocam_", "Omegon") { } }

    /// <summary>OGMA's cameras through ogmacam.dll.</summary>
    public class OgmaProvider : ToupcamProvider { public OgmaProvider() : base("OGMA", "ogma", "ogmacam.dll", "Ogmacam_", "Ogma") { } }

    /// <summary>RisingCam's cameras through nncam.dll.</summary>
    public class RisingCamProvider : ToupcamProvider { public RisingCamProvider() : base("RisingCam", "nncam", "nncam.dll", "Nncam_", "Rising") { } }

    /// <summary>MallinCam's cameras through mallincam.dll.</summary>
    public class MallinCamProvider : ToupcamProvider { public MallinCamProvider() : base("MallinCam", "mallincam", "mallincam.dll", "Mallincam_", "Mallin") { } }

    /// <summary>Orion's StarShoot G cameras through starshootg.dll.</summary>
    public class StarShootProvider : ToupcamProvider { public StarShootProvider() : base("StarShoot", "starshoot", "starshootg.dll", "Starshootg_", "StarShoot") { } }

    /// <summary>
    /// SVBony's cameras that are ToupTek's, through svbonycam.dll. Its other cameras have an SDK of SVBony's own
    /// (Svbony.SvbProvider): the two are told apart in the log, and each lists its own cameras.
    /// </summary>
    public class SvbonyCamProvider : ToupcamProvider { public SvbonyCamProvider() : base("SVBony (svbonycam)", "svbonycam", "svbonycam.dll", "Svbonycam_", "SVBony", "SVBony") { } }

    /// <summary>Bresser's cameras through bressercam.dll.</summary>
    public class BresserProvider : ToupcamProvider { public BresserProvider() : base("Bresser", "bresser", "bressercam.dll", "Bressercam_", "Bresser") { } }
}
