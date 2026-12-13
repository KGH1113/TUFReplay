using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Video;

namespace TUFReplay.Replay.Seeking;

// Moves a paused game's song, song clock, beat counters and background video to another song
// position without restarting the level; the in-place seek and the timeline handoff share it.
internal static class ReplaySongSeek
{
  private static readonly AccessTools.FieldRef<scrConductor, double> NextBeatTime = TryFieldRef<scrConductor, double>(
    "nextBeatTime"
  );
  private static readonly AccessTools.FieldRef<scrConductor, double> NextBarTime = TryFieldRef<scrConductor, double>(
    "nextBarTime"
  );
  private static readonly AccessTools.FieldRef<scrConductor, int> CrotchetsPerBar = TryFieldRef<scrConductor, int>(
    "crotchetsPerBar"
  );

  internal static bool Available => NextBeatTime != null && NextBarTime != null && CrotchetsPerBar != null;

  internal readonly struct Plan
  {
    internal readonly double TargetSongPosition;

    // ADOFAI's music time: the song position before the input offset is taken off.
    internal readonly double MusicTime;
    internal readonly float SongClipTime;

    internal Plan(double targetSongPosition, double musicTime, float songClipTime)
    {
      TargetSongPosition = targetSongPosition;
      MusicTime = musicTime;
      SongClipTime = songClipTime;
    }
  }

  internal static bool TryPlan(scrConductor conductor, double targetSongPosition, out Plan plan, out string reason)
  {
    plan = default;
    reason = null;
    AudioSource song = conductor != null ? conductor.song : null;
    if (conductor == null || !conductor.hasSongStarted || song == null || !(song.pitch > 0f))
    {
      reason = "song_not_started";
      return false;
    }

    double musicTime = MusicTime(song, targetSongPosition);
    float songClipTime = 0f;
    if (song.clip != null)
    {
      if (!IsAlive(song))
      {
        reason = "song_not_playing(listenerPaused=" + AudioListener.pause + ",samples=" + song.timeSamples + ")";
        return false;
      }
      double clipTime = ClipTime(conductor, musicTime);
      if (clipTime < 0d || clipTime >= song.clip.length)
      {
        reason = "outside_song";
        return false;
      }
      songClipTime = (float)clipTime;
    }
    plan = new Plan(targetSongPosition, musicTime, songClipTime);
    return true;
  }

  // Moves a song that plays on by itself, as under the clear screen. One that ended starts again
  // at a position inside it, and one moved past its end stops.
  internal static void PlayOnAt(scrConductor conductor, double targetSongPosition)
  {
    AudioSource song = conductor.song;
    if (song == null || song.clip == null || !conductor.hasSongStarted || !(song.pitch > 0f))
      return;
    double musicTime = MusicTime(song, targetSongPosition);
    double clipTime = ClipTime(conductor, musicTime);
    if (clipTime < 0d || clipTime >= song.clip.length)
    {
      song.Stop();
      return;
    }
    if (!IsAlive(song))
      song.Play();
    MoveSong(conductor, new Plan(targetSongPosition, musicTime, (float)clipTime));
  }

  private static double MusicTime(AudioSource song, double songPosition) =>
    songPosition + scrConductor.calibration_i * song.pitch;

  private static double ClipTime(scrConductor conductor, double musicTime)
  {
    double countdown = conductor.separateCountdownTime ? conductor.crotchetAtStart * conductor.countdownTicks : 0d;
    return musicTime + conductor.addoffset - countdown;
  }

  // ADOFAI pauses with AudioListener.pause, under which isPlaying reads false; the song still
  // resumes from its position when the listener does. A stopped or finished song is at sample 0.
  private static bool IsAlive(AudioSource song) => song.isPlaying || (AudioListener.pause && song.timeSamples > 0);

  // The song keeps playing under the paused listener, so it can jump right away; ADOFAI's
  // ScrubMusicToTime schedules it 0.1 s ahead instead.
  internal static void MoveSong(scrConductor conductor, Plan plan)
  {
    AudioManager audioManager = AudioManager.Instance;
    if (audioManager != null)
      audioManager.StopAllSounds();

    AudioSource song = conductor.song;
    if (song.clip != null)
      song.time = plan.SongClipTime;
    double pitch = song.pitch;
    conductor.dspTimeSong = conductor.dspTime - plan.MusicTime / pitch - conductor.addoffset / pitch;
    // Update recomputes the same value from dspTimeSong next frame. Set it now so the planets,
    // the judgments and the replay clock read the target in this frame already.
    conductor.songposition_minusi = plan.TargetSongPosition;

    // Update moves the beat counters one beat per frame; a skip would replay every beat in between.
    double crotchet = conductor.crotchetAtStart;
    if (crotchet > 0d && plan.TargetSongPosition >= 0d)
    {
      int beat = (int)Math.Floor(plan.TargetSongPosition / crotchet) + 1;
      conductor.beatNumber = beat;
      NextBeatTime(conductor) = beat * crotchet;
      double barLength = crotchet * CrotchetsPerBar(conductor);
      if (barLength > 0d)
      {
        int bar = (int)Math.Floor(plan.TargetSongPosition / barLength) + 1;
        conductor.barNumber = bar;
        NextBarTime(conductor) = bar * barLength;
      }
    }
  }

  internal static void SeekVideo(scrVfxPlus vfx, scrConductor conductor, double targetSongPosition)
  {
    VideoPlayer video = vfx != null ? vfx.videoBG : null;
    if (video == null || !video.isActiveAndEnabled || !(video.isPlaying || video.isPaused))
      return;

    double countdown = conductor.separateCountdownTime
      ? conductor.crotchetAtStart * conductor.adjustedCountdownTicks
      : 0d;
    video.time = targetSongPosition - countdown + vfx.vidOffset;
  }

  // A renamed field after a game update turns the seeks off instead of breaking the mod.
  internal static AccessTools.FieldRef<T, F> TryFieldRef<T, F>(string name)
  {
    try
    {
      return AccessTools.FieldRefAccess<T, F>(name);
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("ReplaySongSeek field " + typeof(T).Name + "." + name, exception);
      return null;
    }
  }
}
