# Freesound Unity Downloader

A powerful, native Unity Editor extension that seamlessly integrates the massive [Freesound.org](https://freesound.org) audio library directly into your engine. Perfect for game audio designers and developers who want ultra-fast prototyping and iterating.

## ✨ Features

- **Live Search & Filtering:** Perform text-based search queries using advanced tags (e.g., `tag:loop`, `duration:[0.0 TO 10.0]`).
- **Seamless OAuth 2.0:** Painless authentication. Uses a secure external proxy (`freesound-api.nullcomma.com/login`) to bounce verification directly back to Unity—**no backend setup required by you.**
- **Visual Waveforms & Smart Cropping:** Left/Right click on dynamically fetched waveforms to set start/end endpoints. Save space by cutting sounds _before_ they encode!
- **FFMPEG Integration:** If FFMPEG is available in your environment, cropped downloads are processed losslessly into your `Assets/` directory.
- **HQ Preview Playback:** Direct low-latency OGG audio streaming for previewing results over the web.

## 📦 Installation

Place the complete folder (`Assets/FreesoundUnityDownloader/`) into your Unity project's `Assets` directory. The tool will automatically compile, providing a new window.

## 🚀 Usage

1. Open the tool via **`Window > Audio > Freesound Downloader`**.
2. Go to the **Settings** tab and authenticate with your Freesound limit-free API account using the **Authenticate Account** button.
3. Configure your local `Download Path`.
4. Switch back to the **Search** tab and find sounds!
5. **Crop Audio:**
   - **Click** and drag on the waveform using your **Left Mouse Button** to define the _start_ time.
   - Use the **Right Mouse Button** on the waveform to delimit the _end_ time.
   - You can also use the integrated `Crop Range` slider.
6. Hit **Download Full Quality** and enjoy!

## 🛠 Required Dependencies

- **Unity 2020.1 or newer.**
- (Optional but Highly Recommended) **FFMPEG**: Used for locally clipping huge WAV/FLAC files after download. The tool can automatically try scanning default path paths.
