The **Planetary** workspace processes high-frame-rate videos of the planets, the Moon and the Sun using the "lucky imaging" technique: record thousands of short frames, keep the sharpest moments when the atmosphere is steady, align and stack them, then sharpen. Five tabs follow the workflow:

| Tab | Does what |
|---|---|
| **Pre-process** | Centre, crop, debayer, sort and reject frames; correct field rotation |
| **Lucky stacking** | Analyse frame quality, align with many alignment points, stack the best frames |
| **Sharpen & deconvolve** | Deconvolution, wavelets, unsharp mask, noise filters, limb and halo protection, colour and tone curves, live on one image, with a profile for each object, for one image or a whole night's |
| **Derotation** | Combine images taken minutes apart by undoing the planet's rotation, also R, G and B into colour |
| **Solar & lunar** | Limb tools, an etalon's sweet spot, prominences from a second exposure, false colour for H-alpha, Ca-K and white light, the heliographic grid and sunspot positions, mosaics |

> Never point a telescope at the Sun without a certified full-aperture solar filter or a dedicated solar telescope.

## Contents

- [Recording tips](#recording-tips)
- [Pre-process](#pre-process)
  - [MP4 and MOV videos](#mp4-and-mov-videos)
  - [Dark frames](#dark-frames)
  - [Clipped areas](#clipped-areas)
- [Lucky stacking](#lucky-stacking)
  - [How sharp the stack is](#how-sharp-the-stack-is)
  - [Jupiter's moons](#jupiters-moons)
- [Sharpen & deconvolve](#sharpen--deconvolve)
  - [Deconvolution](#deconvolution)
  - [Wavelets](#wavelets)
  - [Unsharp mask](#unsharp-mask)
  - [Noise reduction](#noise-reduction)
  - [Limb & halos](#limb--halos)
  - [Colour & tone](#colour--tone)
  - [Caption](#caption)
  - [Profiles](#profiles)
  - [Sharpening many images](#sharpening-many-images)
- [Derotation](#derotation)
  - [Weighing by time](#weighing-by-time)
  - [Filters and colour](#filters-and-colour)
  - [Measuring the orientation](#measuring-the-orientation)
  - [Moons, shadows and rings](#moons-shadows-and-rings)
  - [Clicking a feature](#clicking-a-feature)
  - [Maps, animations and reports](#maps-animations-and-reports)
- [Solar & lunar](#solar--lunar)
  - [Disc](#disc)
  - [Prominences](#prominences)
  - [Colour](#colour)
  - [Heliographic grid](#heliographic-grid)
- [Field rotation on alt-az mounts](#field-rotation-on-alt-az-mounts)
- [WinJUPOS file names](#winjupos-file-names)
- [A complete Jupiter workflow](#a-complete-jupiter-workflow)

## Recording tips

- Use a planetary camera and record SER files. SER keeps the full bit depth and a time stamp for every frame. AVI, MP4 and MOV videos (from a phone or a camera's movie mode) and image sequences also work.
- Record a dark video as well: a few hundred frames with the telescope covered, at the planet's exposure, gain and temperature. [Dark frames](#dark-frames) takes it from the planet's videos.
- Sidralune can frame, focus (with **Live view**) and record SER videos itself in **Observatory → Imaging → Camera → [Planetary](Observatory-and-devices#planetary-video)** with any ASCOM, Alpaca or INDI camera, and **Open in Planetary** brings the result straight into the Pre-process tab. Those interfaces transfer whole frames, so for the highest frame rates record with the camera maker's software or a dedicated capture program (SharpCap, FireCapture) and open the file here.
- Choose a focal ratio of about 5 × the pixel size in micrometres (f/15 for 2.9 µm pixels). **Settings → Equipment** shows the Nyquist focal ratio for your camera.
- Keep exposures short (2–15 ms) and gain high enough for a histogram around 50–70%.
- Limit each video to the time the planet takes to rotate noticeably: about 60–90 seconds for Jupiter, 3 minutes for Saturn and Mars. [Derotation](#derotation) lets you combine several such videos.

## Pre-process

The **Pre-process** tab prepares a video for stacking. Click **Open source…** to load a SER, AVI, MP4 or MOV video or a sequence of images, and drag the slider to preview individual frames. All options are in the property grid on the right:

| Group | Options |
|---|---|
| Frame range | **First frame**, **Last frame** (−1 for the end), **Frame step** |
| Colour | **Debayer** (with **Debayer method** and **Force bayer**), **Convert to mono** |
| Object detection | **Object mode**: Planetary (small object, centred), FullDisc (Sun or Moon whole disc), Surface (close-ups of the Moon or Sun where the disc fills the frame; no centring), None. **Detection threshold** (−1 for automatic, Otsu's method) |
| Centring and cropping | **Centre object**, **Crop width** / **Crop height** (0 for automatic: object size × **Auto crop margin**) |
| Rejection | **Reject edge frames** (object touching the frame edge), **Min/Max object size fraction** (relative to the median size, rejects frames distorted by seeing or clouds), **Reject brightness outliers** with **Brightness tolerance** |
| Orientation | **Rotate deg**, **Flip horizontal**, **Flip vertical** |
| Field rotation | **Field derotation** (rotate frames to undo alt-az field rotation), **Field derotation measure** (estimate the rotation from the images instead of computing it), **Alt az mount**. Choose the target in **Field derotation target** on the toolbar |
| Dispersion | **Align RGB channels**: corrects atmospheric dispersion (colour fringes) at low altitude |
| Levels | **Gain**, **Gamma** (also brighten the preview of dim videos) |
| Quality | **Estimate quality** with **Metric** (Laplacian, Gradient or LocalContrast), **Keep best percent** or **Keep best count**, **Order** (Original or Quality) |
| Output | **Format** (Ser, Avi, Fits, Tiff, Png, Bmp, Jpeg), **Output bit depth**, **Output folder**, **Output name**, **Max frames per file** (split long videos), **Win jupos naming** and **Planet code** |

Frames are shown as recorded, without the automatic stretch of the deep-sky workspaces, which would turn the black sky around a planet into noise. The same goes for every tab of the Planetary workspace.

The options can be changed while a run is working: the run keeps the settings it started with, and the changes apply to the next run. The same holds in Lucky stacking.

Click **Process**. The **Frame quality** plot shows every frame's quality score and which were kept, and a summary toast reports how many frames were written and why others were rejected. Click **Stacking →** to open the result in the Lucky stacking tab (the first file when **Max frames per file** split it; frames saved as images open together). The button waits while a stack is running there.

Pre-process and Lucky stacking each have their own video, so you can pre-process one recording while another is being stacked. While a tab works, its own **Open source…** and start button wait for it, and while a deconvolution runs in Sharpen & deconvolve, **Sharpen →** waits too.

Pre-processing is optional for good videos of planets, but it shrinks files dramatically (a cropped 300 × 300 video instead of full frame), removes bad frames, and is essential for field derotation.

### MP4 and MOV videos

MP4 and MOV videos (H.264, and HEVC where Windows has its HEVC Video Extensions) are decoded by Windows Media Foundation, which is part of Windows. They are 8-bit and compressed, so record SER when you can. Opening one decodes it once into an uncompressed file in the temporary folder, with the progress in the status bar, so the tabs read its frames as fast as a SER's; the file is deleted when another video is opened or Sidralune closes. A grey video stays grey. Each frame's time is the video's creation time plus the frame's time in the video. Some cameras write their clock's local time there, so check the time before derotating. On the N editions of Windows, install the Media Feature Pack first.

### Dark frames

**Dark frames**, at the top of the options in Pre-process and Lucky stacking, takes hot pixels, amp glow and the camera's offset out of every frame. Record a dark video with the telescope covered, at the planet's exposure, gain and temperature, click **Choose…** and pick it, or dark images. Up to 500 of its frames are averaged into a master dark, which is then taken from every video opened in either tab, as recorded and before debayering. The line under the buttons says which dark is in use.

- The dark must be the size of the video; a dark of another size is not used, and a notification says so.
- Pre-process's results have the dark taken already, so **Stacking →** does not take it again.
- Pixels clipped in a frame stay at full scale.
- **Remove** goes back to the frames as recorded. The dark is kept until Sidralune closes.

### Clipped areas

**Show clipped areas** hatches every pixel at full scale in any colour with magenta stripes (red in night vision mode). Those pixels were brighter than the camera or the file could hold, and their detail is lost. The box is in Pre-process, Lucky stacking and Sharpen & deconvolve, and one setting serves all three.

- In a recording, lower the gain or the exposure until none show on the planet.
- A stack keeps a pixel clipped where most of the frames used there were, so it shows what the video lost.
- In Sharpen & deconvolve, the hatching shows where sharpening or the tone settings push detail past white.

## Lucky stacking

The **Lucky stacking** tab is a lucky-imaging stacker with multi-point alignment.

1. Click **Open source…**, or **Stacking →** in the Pre-process tab to bring its result here.
2. Enter the percentages of frames to stack in **Stack %**, for example `10, 25, 50`; one stack is made for each.
3. Click **Analyse & stack**. **Stop**, next to it, ends a stack part way. **Stop** next to **Process** in Pre-process does the same for pre-processing.

What happens:

1. **Quality analysis**: every frame is scored with the chosen metric after a light blur (**Noise robust**) so that noise does not count as detail. The **Frame quality (sorted)** plot shows the scores from best to worst, with markers at your percentages; a steep curve means variable seeing.
2. **Reference**: the best frames (about 5%, or **Reference frames**) are averaged into a clean reference image.
3. **Global alignment**: every frame is aligned to the reference, either on the planet's disc (**Align** Planet) or on surface features (Surface, for lunar and solar close-ups).
4. **Alignment points**: a grid of boxes (**Ap size** pixels, placed where the image is brighter than **Ap min brightness**) is laid over the object. Each box is aligned separately in every frame within **Ap search radius**, which corrects the local distortions caused by seeing. **Multi scale aps** adds larger boxes for robustness. The boxes are drawn on the preview.
5. **Local frame selection**: with **Local quality** on, each alignment point uses the best frames for that area, not just the globally best frames, since seeing varies across the image.
6. **Stacking**: the selected parts of the selected frames are combined with smooth blending between alignment points. **Drizzle scale** (1, 1.5, 2 or 3) can increase resolution for undersampled data. **Normalize** equalises brightness between frames.

**Next stack** cycles through the stacks you made, each with its own line under the image (see [How sharp the stack is](#how-sharp-the-stack-is)). **Save stacks…** writes them as 16-bit TIFF files, named with the WinJUPOS convention and the percentage (for example `2026-10-18-2215_3_0000_p25.tif`) when the video has time stamps. When the video's name or folder names the planet, its one-letter code follows the time (`2026-10-18-2215_3-J_0000_p25.tif`), so the Sharpen & deconvolve tab knows which profile to use. **Sharpen →** sends the current stack to the next tab.

**Derotate** on the toolbar (Jupiter, Saturn, Mars or Venus; off by default) turns every frame back to the middle time of the frames before it is used, so a video longer than the planet allows, or several in a row, stacks without smearing. To stack several videos as one, select them all in **Open source…**; they must be the same size and kind, and their frames keep their own time stamps (SER videos have them; derotation needs them). The pole comes from the ephemeris, turned by the **Image north angle (°)** and **Mirrored** set in the Derotation tab; when the planet turns at least 4.5° during the frames, the stacker measures both from the frames themselves instead, as **Measure orientation** does. The stack's time is the middle time, and the notification says how far the planet turned.

Other options: **Use field derotation** applies the per-frame rotation from pre-processing; **Max frames in memory** limits memory use for long videos; **Sharpen** applies a quick wavelet sharpening to the output.

### How sharp the stack is

The line under the image describes the stack shown, for example *Best 25%: 312 frames · signal down to 3.1 px (0.42″) · the telescope's limit 0.41″ (λ/D at 550 nm) · the quality curve's knee suggests 18%*:

| Part | Meaning |
|---|---|
| **Best 25%: 312 frames** | The frames used, at least at one alignment point |
| **signal down to 3.1 px (0.42″)** | The finest detail the stack really holds. The frames are also stacked in two halves, taking turns down the quality order, and the halves are compared scale by scale (Fourier ring correlation): detail on the planet is the same in both, noise is not. The finest scale at which they still agree is given in the stack's pixels and, with the scale of the equipment in use (or the Caption's **Scale**, less for a drizzled stack), in arcseconds |
| **the telescope's limit** | The finest detail the telescope can pass, λ/D at 550 nm. Seeing and noise usually keep a stack well above it |
| **signal down to the pixels (2 px)** | The detail reaches the pixel grid: the image is undersampled, and a longer focal ratio would show more |
| **the quality curve's knee suggests 18%** | Where the quality curve bends, marked **knee** on the plot. With seeing that varies in the usual way, it is where the few sharpest frames give way to the ordinary run of them; when the curve has no such bend, it is where the worst frames (clouds, a planet at the edge) fall away. **Use the knee** puts it in **Stack %** for the next run |

More frames lower the noise and sharper frames raise the detail, so compare the stacks of different sizes. Too few frames (fewer than four) cannot be measured.

### Jupiter's moons

A stack of Jupiter shows Io, Europa, Ganymede and Callisto where they were at the stack's time, a moon in transit on the disc, and the moons' shadows on it (dashed circles). The stack is Jupiter's when the video's name or folder names it, or when **Derotate** is set to Jupiter, and it needs the video's time stamps.

When moons are in the frame, the labels are placed by finding them there, so the camera's turn need not be known. Otherwise the pole comes from the ephemeris, turned by the Derotation tab's **Image north angle (°)** and **Mirrored**, or as measured when derotating. The labels are drawn on the view only, not in saved stacks; untick **Label Jupiter's moons**, under **Show clipped areas**, to hide them.

## Sharpen & deconvolve

Stacked planetary images look soft until they are sharpened. Open an image with **Open image…** or send one from Lucky stacking with **Sharpen →**.

The tab works in two layers:

- The **source image**: the image you opened, with the **steps** you applied to it. Deconvolution and channel alignment are steps: they change the source, and the line under their buttons lists them in order ("Steps: Deconvolution 2.0 px, 15 iterations → Align RGB channels").
- The **live settings**, applied on top of the source in this order: wavelets, unsharp mask, a noise filter, limb and halo protection, then colour and tone. There is no button. A moment after you change one, the image is made again from the source (the status bar shows a "Wavelets" task meanwhile). The settings never pile up, so setting one back undoes it.

The settings are in sections under the buttons; click a section's title to open or close it.

**Save result…** saves the image as shown: the source with the live settings. It suggests the image's own name ending in `_sharpened`, in the image's folder.

### Deconvolution

| Setting | Meaning |
|---|---|
| **Method** | **Richardson-Lucy (TV)**: iterative, with total-variation regularisation to limit noise. **Wiener**: in one pass, in the frequency domain; fast, and good for a strong, even blur |
| **PSF** | The blur to undo. **Gaussian**, **Deconv. FWHM** pixels wide, or **From an image…**: a recorded PSF taken from an image of a star, or of a moon of the planet, recorded with the same telescope and camera. The image's brightest point of light is taken, out to where it fades into the sky. The file's name is shown under the list |
| **Iterations** | Richardson-Lucy only: more sharpen more and amplify noise more |
| **Wiener K** | Wiener only: how much noise to expect; raise it if Wiener makes the image grainy or ringed |

Click **Deconvolve**. Use it gently (FWHM 1.5–3 px, 10–30 iterations). A deconvolution is a step, so it always sits under the live settings, which are applied again to the result.

**Align RGB channels (ADC)** registers the red and blue channels onto green, removing the colour fringes of atmospheric dispersion. It is a step too.

**Stop**, under these two buttons, ends a deconvolution part way, or a channel alignment between the red and the blue channel; the image is left as it was. **Revert to the opened image** takes all the steps off again; the live settings stay as they are.

### Wavelets

Six **Layer** sliders amplify detail at 1, 2, 4, 8, 16 and 32 pixel scales using the à trous (B3 spline) wavelet transform, and **Denoise** soft-thresholds the finest layers against the measured noise first. Start from the defaults (layers 1–3 at 120, 60 and 20, the rest at 0, Denoise at 60) and adjust: layer 1 brings out the finest detail but also the noise, so for a noisy stack lower it or raise **Denoise**.

**Sharpen the luminance only** sharpens (and filters, see below) the brightness and adds the same change to each colour channel, so the colours stay as they were and no colour noise is made. It is a good choice for colour cameras, whose channels are noisier than their sum.

### Unsharp mask

A classic unsharp mask after the wavelets: **Radius** is the width of the blur in pixels, **Amount** how strongly the difference is added back (0 is off). A small radius (1–2 px) brings out fine detail that the wavelet layers leave between their scales.

### Noise reduction

A **Filter** after the sharpening, which smooths the grain it brings out while keeping edges:

| Filter | What it does |
|---|---|
| **None** | No filter (the default) |
| **Bilateral** | Averages neighbours weighted by both distance and likeness, so edges, which differ, are left alone. The strongest of the three |
| **Sigma** | Averages only the neighbours whose values are close to the pixel's own. Gentler, and keeps fine structure better |
| **Bilateral, then sigma** | Both, one after the other |

**Strength** scales how different two pixels may be and still be averaged, in units of the grain measured on the planet (100 = once the grain). Raise it until the grain is gone, and stop before the belts and spots soften.

### Limb & halos

Sharpening leaves a bright rim inside a planet's limb and a dark ring outside it, and can push bright areas past white.

- **Protect limb** takes the sharpening off in a band along the limb (3% of the radius, at least 2 pixels, fading out over as much again). The disc is found as in the Derotation tab. 100 leaves the limb exactly as it was in the source.
- **Suppress halos** pulls each pixel back towards the range of its neighbours in the source: never brighter than the brightest of them, never darker than the darkest. Bright rims and dark rings, which go past both, are taken off, and so is highlight clipping, while detail inside that range stays sharpened. It works everywhere, around moons and ring edges too.

### Colour & tone

| Setting | Meaning |
|---|---|
| **Normalise the colour** | Scales red and blue so the planet is grey on average, as a white balance. Only the planet counts, not the sky, which may be coloured in twilight |
| **Saturation** | 100 leaves the colour as it is, 0 makes the image grey |
| **Gamma** | Above 100 brightens the mid-tones, below darkens them; black and white stay |
| **Contrast** | An S-curve that keeps black, white and the middle grey: positive deepens the shadows and brightens the highlights |
| Curve | A tone curve over everything else. Click to add a point, drag a point to move it, right-click or double-click a point to remove it. The ends stay at the left and right edges and move only up and down. The curve passes through its points without swinging past them. **Straight curve** takes the points off |

The **Solar & lunar** tab has a separate **Wavelet sharpen** button with fixed settings, for quick full-disc sharpening.

### Caption

With **Add a caption under the image**, a black band with the observation's details is put under the image, in the preview, in **Save result…** and in what **Sharpen files…** and **Watch folder…** save:

- the object and the time (from FITS `DATE-OBS` or the WinJUPOS file name), in UT;
- the central meridian at that time: Systems I, II and III for Jupiter, the one longitude for Saturn, Mars and Venus;
- the **Instrument** and the **Scale (″/px)**, which start from the equipment in use (the telescope with its reducer or Barlow, and the camera) and can be changed;
- the **Observer** and the site, and any **Notes**.

The object is the one chosen in **Profile**, else the one the file name gives. The caption's settings are kept with the other settings, and the Derotation tab's results, animations and reports use them too.

### Profiles

Jupiter, Saturn, Mars and the Moon each need their own sharpening, so the tab keeps a **profile** for each object: the steps, the deconvolution settings and all the live settings. **Profile** shows the object the settings are for: **Other** (images whose object is not known), the Sun, the Moon or a planet.

- **The object comes from the file name.** When you open an image, Sidralune looks for the object in its name, then in the names of the folders above it:
  - an English name, also at the start of a word (`Jupiter`, `JupiterRGB`), or a short name as a whole word (`Jup`, `Sat`, `Ven`, `Mer`, `Ura`, `Nep`), as FireCapture writes them;
  - the one-letter code that Pre-process and **Save stacks…** put after a WinJUPOS time (`2026-11-28-2130_4-J_0000.tif`);
  - the folder SharpCap files captures under (`Saturn\2026-11-28\21_30_45\`), or the video's folder above AutoStakkert's `AS_P25`.

  **Profile** then switches to that object. When nothing names it, **Profile** stays as it was.
- **When opening: Apply the profile** (on by default) applies the object's profile to the image: its settings are shown and its steps are run on the image, in order. Turn it off to open images as they are.
- **Choosing an object in Profile** applies its profile to the image in the same way. An object without a profile keeps the settings shown, so you can make one for it.
- **A profile is kept** when you click **Save result…**, **Sharpen files…** or **Watch folder…**: the settings shown become the profile of the object in **Profile**. A toast after **Save result…** says which profile was kept. Profiles are kept with the other settings, so they are there next time.

**Save preset…** saves the settings shown, steps included, to a file, and **Load preset…** applies one as choosing a profile does: its settings are shown and its steps are run on the image, while **Profile** stays on the object chosen. Use presets to keep more than one set of settings for an object (good and poor seeing, say) or to share them. They are kept in a `Sharpening presets` folder beside Sidralune's settings unless you choose another.

### Sharpening many images

**Sharpen files…** sharpens a whole night's stacks at once. Choose the files (the dialog opens in the folder of the image you have open; Ctrl+A selects them all). Each image gets its own object's profile, so stacks of Jupiter, Saturn and Mars can be done together. An image whose object is not known, or whose object has no profile yet, gets the settings shown. Each result is saved beside its image as a 16-bit TIFF, with `_sharpened` added to the name (`2026-11-28-2130_4-J_0000_sharpened.tif`), so WinJUPOS still reads the time. Results are never sharpened again. A toast says how many images were done, and names the first that could not be. **Stop** ends it after the image being sharpened.

**Watch folder…** does the same with each new image that appears in a folder, or in a folder under it, while you go on stacking. Choose the folder your stacker saves into, or the folder of the videos (AutoStakkert puts its stacks in a folder such as `AS_P25` beside the video). Sidralune waits until a new image has been written completely, then sharpens it with its object's profile and says so in a toast. An image that is saved again later is sharpened again. Watching runs beside the tab's own work, and the line under the buttons says which folder is watched. Click **Stop watching** to end it.

## Derotation

Jupiter rotates once every 9 h 55 min, so features move visibly in a couple of minutes. The **Derotation** tab combines several stacked images taken over 10–30 minutes, which raises the signal-to-noise ratio and allows stronger sharpening. It also brings images taken through different filters to one moment, so a mono camera's R, G and B, recorded minutes apart, make one colour image.

1. Click **Add images…** and select stacks of the same planet. Each image's time comes from its FITS `DATE-OBS` or from a WinJUPOS-compatible file name (`YYYY-MM-DD-HHMM_T`, see below). The images appear in a list in time order, each with its filter; click one to view it. **Remove selected** (or the Delete key) takes images out again and **Clear list** empties it; the target time follows the images that are left.
2. Choose the **Planet** (Jupiter, Saturn, Mars or Venus).
3. Set the **Target time (UTC)**, normally the middle of the series.
4. Set **Image north angle (°)** if your images are not north-up, and tick **Mirrored** if they are mirror-reversed (taken with a diagonal), or let **Measure orientation** find both (see below).
5. Tick **Compensate** next to **Limb darkening comp.** to correct for the darkening towards the limb.
6. Click **Derotate & stack to target time**. **Stop**, under it, ends derotating (or loading images) part way.

Each image's disc is detected (limb fitting), then re-projected on the planet's oblate spheroid as if it had been taken at the target time, using the planet's rotation period, the sub-Earth latitude and the pole's position angle from the ephemeris. The re-projected images are combined, and **Save result…** stores the derotated stack. The line under the buttons gives the disc, how many images were used and how the filters were combined.

Rotation periods used: Jupiter System III (9 h 55 m 29.7 s), Saturn System III (10 h 39 m 22 s), Mars (24 h 37 m 22 s) and Venus' cloud tops (about 96 hours, retrograde).

### Weighing by time

An image taken far from the target time has been turned a long way, and what it shows of the planet's edges has been stretched the most. So each image is weighed by how far it was turned:

| Setting | Meaning |
|---|---|
| **Leave out beyond (°)** | Images more than this far from the target time, in degrees of the planet's rotation, are left out (20° by default: about 33 minutes for Jupiter, 70 for Mars). 0 uses every image. The image nearest the target time is always used |
| **Weight of the farthest (%)** | The weight of an image at that limit; the nearest weigh 100% and the weights fall evenly between. 100 weighs all alike: more signal and less noise, while features that change during the series (clouds, shadows) soften. Lower keeps them truer |

### Filters and colour

Each image's filter is read from its file name, the last filter word in it: `R`, `G`, `B`, `L`, `IR` (also `IR685`, `IR-pass`), `CH4`, `UV`, or `Red`, `Green`, `Blue`, `Lum`. FireCapture's names put the observer's initial first and the filter after it (`2026-11-28-2130_4-B-R-Jup`: observer B, filter R), which is why the last one counts. Colour images are **Colour**, and a mono image whose name names no filter is **L**. To change it, select images in the list and choose another **Filter**.

The images of each filter are derotated and stacked separately, all to the same target time and onto the first image's disc, so they line up. Then:

- **Colour** images, or **R**, **G** and **B** together, make the colour;
- **L**, or **IR** when there is no L, is used as the luminance: the colour image's brightness becomes the L or IR image's, and its colour stays (LRGB);
- filters that make no colour (R and G without B, for example) are stacked together as one.

### Measuring the orientation

**Measure orientation** finds the image north angle and whether the images are mirrored, so nothing has to be measured by hand. It takes the first and the last image in the list: the first is derotated to the last one's time with each pole angle and both mirrorings tried, and the one whose fine detail matches the last image best is kept. The planet must turn at least 3° between the two (5 minutes for Jupiter, 15 for Mars), and the more it turns the surer the result. **Image north angle (°)** and **Mirrored** are then filled in, and a notification gives them.

Seen nearly from its equator a mirrored planet turns like an unmirrored one with its pole elsewhere, so the two cannot be told apart; derotating gives the same result either way, and Sidralune then keeps it unmirrored.

### Moons, shadows and rings

Jupiter's moons and their shadows move along the moons' orbits, not with the planet's rotation, so derotating would put each image's shadow in a different place: a smeared, doubled shadow and faint copies. With **Follow moons and shadows** (Jupiter only, on by default), Sidralune works out where each moon in transit and each shadow on the disc is in every image and at the target time. Each image is left out where its own moons and shadows are, and they are moved, as each image shows them, to where they are at the target time. The shadows are where the line from the Sun through each moon meets Jupiter, from the moons' positions in Meeus' *Astronomical Algorithms* (chapter 44).

Saturn's rings look the same as the planet turns, so they are kept as they are wherever they are seen, beside the globe or in front of it, and only the globe is derotated. Saturn's disc is found from the rings' length (they always reach 2.27 equatorial radii along their long axis) rather than from its limb, which the rings hide.

### Clicking a feature

After **Derotate & stack to target time**, click a feature on the planet (a spot, a festoon, a dark marking on Mars). A notification gives its longitude at the target time and its latitude: for Jupiter in System I within 10° of the equator and in System II elsewhere, for Saturn in System III, for Mars in its own longitudes. **Central meridian transits** then opens [Solar system → Planets & moons](Solar-system#planets--moons) with that longitude, listing when the feature is on the central meridian over the coming week, and so best placed to be imaged again. It is not offered for Venus, whose clouds turn in about four days while its longitudes follow the surface's 243.

### Maps, animations and reports

| Button | What it makes |
|---|---|
| **Map** | A cylindrical map of the planet from the images in the list, each at its own time and central meridian: longitude across, from 360° at the left to 0° at the right (Jupiter in System II), latitude from +90° at the top to -90° at the bottom, with a 30° grid. Where several images show a place, the one that sees it most squarely counts most, and the edges of the disc are left out. The map is shown in the tab; **Save result…** saves it |
| **Animation…** | An animated GIF, or an MP4 video (H.264, made by Windows) when you choose that type or name: **Animation frames** pictures of the planet at evenly spaced times from the first image to the last, each derotated and combined from all the images as **Derotate & stack to target time** does, shown at **Frames per second** and looping. With the caption on, each picture has its own time and central meridian |
| **Report…** | An observation report as one web page, with its pictures inside it: the observer, site, instrument, scale, target time and central meridian, the derotated result, the map, and a table of the images with their filter, time, central meridian, how far each was turned and its weight. Open it in a browser to read or print it, or to save it as a PDF |

## Solar & lunar

Tools for full-disc and close-up images of the Sun and Moon. Click **Open image…**, or **Stitch mosaic tiles…** to combine overlapping tiles of the Moon or Sun into one image (select the tiles in order, left to right, top to bottom; their overlaps are matched and blended). Each tool works on the image shown; **Stop** ends whichever is working, leaving the image as it was, and **Save…** saves the result. The line under the buttons gives the limb found. The tools are in sections; click a section's title to open or close it.

### Disc

| Tool | Description |
|---|---|
| **Detect limb** | Fits a circle to the disc's edge, shown dashed. It takes the outermost steep edge from the centre outwards, so a bright patch on the disc (an etalon's sweet spot, a clipped area) is not taken for the limb. The tools that need the limb find it themselves |
| **Set the limb by clicking** | For a disc the detection gets wrong (a partial disc, haze, a very uneven image): click three or more points on the disc's edge, spread round it; the circle through them is drawn as you click, and every tool uses it. Click **Finish the limb** to stop clicking. **Detect limb** finds it automatically again |
| **Flatten limb darkening** | Divides out the Sun's limb darkening so the disc has an even brightness and surface detail is visible to the edge. **Limb flattening** sets the strength |
| **Flatten the sweet spot** | Takes out the uneven brightness an H-alpha etalon leaves across the disc (its "sweet spot"), and a gradient from a tilted filter or an uneven flat, while filaments, plage and spots stay. Limb darkening stays too; flatten it separately. A sweet spot right in the middle of the disc looks like limb darkening and is not taken out. **Sweet-spot flattening** sets the strength |
| **Wavelet sharpen** | Quick full-disc sharpening with fixed settings |

### Prominences

| Tool | Description |
|---|---|
| **Enhance prominences** | Brightens the region just outside the limb (with **Prominence gain** and **Prominence gamma**) so that H-alpha prominences show at the same time as the disc |
| **Add a prominence exposure…** | Disc and prominences from two exposures: choose a longer exposure of the same disc, taken the same way up, with the prominences well exposed and the disc burnt out. It is moved and scaled onto this image by the two limbs, its sky is taken off, and its prominences are laid round this disc at about the brightness of the disc's edge, blended over a few pixels at the limb |
| **Invert the disc only** | Shows the disc as a negative, filaments and spots bright and the limb a bright ring, while the prominences stay positive. The disc keeps its range of brightness |

### Colour

Choose the **Filter** and click **Colourise** to turn a mono image into the colours it is usually shown in: **H-alpha** orange-red, **Calcium K** violet, **White light** warm yellow. A colour image is made mono first. **Invert (negative)** inverts the whole image.

### Heliographic grid

Positions on the Sun need the time the image was taken and which way the camera was turned:

- **Time (UTC)** comes from the image (FITS `DATE-OBS` or a WinJUPOS file name) and can be typed in. The Sun's axis (P), its tilt (B0) and the Carrington longitude of the central meridian (L0) are taken from it.
- **Image north angle (°)** and **Mirrored** say how the image is turned and whether it is mirror-reversed (a star diagonal or a Herschel wedge). They are kept for the next session.

**Show the heliographic grid** draws latitudes and Carrington meridians every **Grid every** degrees on the disc, the equator and the central meridian bolder. Set the north angle so the grid lies the way the spots move, west along the parallels.

**Find sunspots** finds the spots on a white-light (or Ca-K) disc and numbers them on the image, largest first. For each, the list gives its latitude, its Carrington longitude (L), its distance from the central meridian (west +) and its area in millionths of the visible hemisphere (MSH), corrected for foreshortening. In H-alpha, filaments are as dark as spots and are found too.

Click the disc for the latitude and Carrington longitude of any place; it is marked on the image. The grid, the spots and the marks are drawn on the view only, not in the saved image.

## Field rotation on alt-az mounts

On an altitude-azimuth mount (a Dobsonian, a fork mount without a wedge, most GoTo mounts), the field of view rotates around its centre as the object crosses the sky, at a rate that depends on the latitude, the altitude and the azimuth. For planetary videos of a minute or two this rarely matters, but for long sequences, mosaics and derotation it does.

In **Pre-process**, choose the object in **Field derotation target**, tick **Field derotation** and **Alt az mount**. Sidralune computes the parallactic angle for each frame's time stamp from your site and rotates every frame back to the orientation of the first one. If the time stamps are missing or wrong, tick **Field derotation measure** to estimate the rotation between frames from the images themselves instead.

Note that this field rotation is different from the planet's own rotation, which is handled by [Derotation](#derotation).

## WinJUPOS file names

WinJUPOS identifies images by the time in their file names, in the form `YYYY-MM-DD-HHMM_T`, where `T` is the tenth of a minute (UTC) at the middle of the recording. Sidralune writes `YYYY-MM-DD-HHMM_T-Planet_NNNN` when pre-processing with **Win jupos naming** (the planet part comes from **Planet code** and is left out when empty; `NNNN` is a running number), and `YYYY-MM-DD-HHMM_T-Planet_NNNN_pXX` from **Save stacks…** (`XX` is the stack percentage; the planet part is the one-letter code of the planet the video's name or folder names, and is left out when none does). WinJUPOS reads the time from these names, and so does the Derotation tab. **Sharpen files…** adds `_sharpened` at the end, which keeps the time readable.

## A complete Jupiter workflow

1. Record five 90-second SER videos in a row with a colour camera (a [sequence](Sequencer#instructions) with **Record video** in a loop can do this unattended).
2. **Pre-process** each: Object mode Planetary, Centre object, Reject edge frames, Keep best percent 100, Format Ser, Win jupos naming on.
3. **Lucky stacking**: Stack % `25`, Ap size 48, Local quality on. **Save stacks…**.
4. **Derotation**: add the five stacks, planet Jupiter, target time in the middle, **Derotate & stack to target time**, **Save result…**.
5. **Sharpen & deconvolve**: open the derotated image, deconvolve gently, then wavelet sharpen with layer 2 strongest, **Align RGB channels (ADC)**, raise **Protect limb** if a bright rim shows, turn on the **Caption**, and **Save result…**. These settings become the Jupiter profile.
6. Optionally fine-tune colour and levels in [Process](Image-processing).
7. On later nights, **Sharpen files…** sharpens all the Jupiter stacks with that profile in one go, or **Watch folder…** sharpens each stack as soon as it is saved.
