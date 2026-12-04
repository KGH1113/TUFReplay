// Recording: one run's encoder stream, written as Matroska on its own thread.
#include <new>

#include "relay/recording.hpp"
#include "relay/relay.hpp"

namespace tufreplay::camera {

int32_t Recording::set_output(OsHandle handle) {
  std::lock_guard<std::mutex> lock(gate_);
  if (output_ != kInvalidHandle || cancelled_.load() || finished_.load()) return TUFREPLAY_CAMERA_ERROR_INVALID_ARGUMENT;
  if (!duplicate_handle(handle, &output_)) return TUFREPLAY_CAMERA_ERROR_INVALID_ARGUMENT;
  auto *argument = new (std::nothrow) std::shared_ptr<Recording>(shared_from_this());
  if (argument == nullptr || !writer_.start(&Recording::writer_entry, argument)) {
    delete argument;
    close_handle(output_);
    output_ = kInvalidHandle;
    return TUFREPLAY_CAMERA_ERROR_OUT_OF_MEMORY;
  }
  return TUFREPLAY_CAMERA_ERROR_NONE;
}

int32_t Recording::begin(int64_t boundary, int64_t now) {
  return relay_ != nullptr && relay_->begin(shared_from_this(), boundary, now) ? TUFREPLAY_CAMERA_ERROR_NONE
                                                                            : TUFREPLAY_CAMERA_ERROR_STOPPED;
}

void Recording::writer_entry(void *opaque) {
  std::unique_ptr<std::shared_ptr<Recording>> recording(static_cast<std::shared_ptr<Recording> *>(opaque));
  (*recording)->run_writer();
}

void Recording::run_writer() {
  lower_current_thread_priority();
  MatroskaWriter stream(*this, width_, height_, frame_rate_, frequency_);
  // The warm-up frame opens the encoder session now instead of at the first
  // captured frame, which a hardware encoder can take seconds to do.
  bool failed = stream.write_header() != MatroskaWriter::Result::Ok
    || stream.write_warm_up_frame() != MatroskaWriter::Result::Ok;
  if (failed) write_failed_.store(true);
  while (!failed) {
    Frame *frame = frames_.take();
    if (frame == nullptr) break;
    MatroskaWriter::Result result = stream.write_frame(frame->pixels, frame->ticks);
    frame->release();
    if (result != MatroskaWriter::Result::Ok) {
      // FFmpeg's -fs closes its input after the limit; earlier failures are real.
      if (written_.load() > 0 && result == MatroskaWriter::Result::WriteFailed)
        output_closed_early_.store(true);
      else
        write_failed_.store(true);
      break;
    }
    if (written_.load() == 0) first_ticks_.store(stream.first_timestamp_ticks());
    duration_us_.store(stream.duration_us());
    written_.fetch_add(1);
  }
  frames_.dispose();
  {
    std::lock_guard<std::mutex> lock(gate_);
    close_handle(output_); // End of stream lets the encoder finalize the MP4.
    output_ = kInvalidHandle;
  }
  writer_finished_.store(true);
}

void Recording::detach() {
  if (relay_ != nullptr) relay_->detach(this);
}

void Recording::seal() {
  sealed_.store(true);
  detach();
  frames_.complete();
}

int32_t Recording::finish(int32_t timeout_ms, tufreplay_camera_recording_stats *stats) {
  seal();
  bool started;
  {
    std::lock_guard<std::mutex> lock(gate_);
    finished_.store(true);
    started = writer_.started();
  }
  bool done = true;
  if (started)
    done = writer_.wait(timeout_ms);
  else
    frames_.dispose();
  get_stats(stats);
  if (stats != nullptr) stats->writer_finished = done ? 1 : 0;
  return done ? 1 : 0;
}

void Recording::cancel() {
  cancelled_.store(true);
  detach();
  frames_.dispose();
}

void Recording::get_stats(tufreplay_camera_recording_stats *stats) const {
  if (stats == nullptr) return;
  stats->written_frames = written_.load();
  stats->first_timestamp_ticks = first_ticks_.load();
  stats->duration_us = duration_us_.load();
  stats->dropped_frames = frames_.dropped();
  stats->writer_finished = writer_finished_.load() ? 1 : 0;
  stats->write_failed = write_failed_.load() ? 1 : 0;
  stats->output_closed_early = output_closed_early_.load() ? 1 : 0;
  stats->capture_failed = capture_failed_.load() ? 1 : 0;
}

} // namespace tufreplay::camera
