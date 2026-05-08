using System;
using System.Collections.Generic;
using UnityEngine;

namespace Moomory.Editor.Freesound
{
    [Serializable]
    public class FreesoundSearchResponse
    {
        public int count;
        public string previous;
        public string next;
        public List<FreesoundSound> results;
    }

    [Serializable]
    public class FreesoundSound
    {
        public int id;
        public string name;
        public string type;
        public List<string> tags;
        public float duration;
        public FreesoundPreviews previews;
        public FreesoundImages images;
    }

    [Serializable]
    public class OAuthTokenResponse
    {
        public string access_token;
        public string scope;
        public long expires_in;
        public string refresh_token;
    }

    [Serializable]
    public class FreesoundPreviews
    {
        public string preview_lq_mp3;
        public string preview_hq_mp3;
        public string preview_lq_ogg;
        public string preview_hq_ogg;
    }

    [Serializable]
    public class FreesoundImages
    {
        public string waveform_m;
        public string waveform_l;
        public string spectral_m;
        public string spectral_l;
    }
}
