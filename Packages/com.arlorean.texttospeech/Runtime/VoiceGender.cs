namespace TextToSpeech
{
    /// <summary>
    /// The actor's gender, used to filter every service's voice list. Any = no filter. Voices a service tags
    /// "neutral" are listed under both Male and Female.
    /// </summary>
    public enum VoiceGender
    {
        Any,
        Male,
        Female,
    }
}
