#ifndef TUFREPLAY_CAMERA_RECORDING_HPP
#define TUFREPLAY_CAMERA_RECORDING_HPP

#include <atomic>
#include <climits>
#include <cstdint>
#include <memory>
#include <mutex>

#include "formats/matroska_writer.hpp"
#include "frames/frames.hpp"
#include "platform.hpp"
#include "tufreplay_camera.h"

namespace tufreplay::camera {

class Relay;

// One run's encoder stream. It is prepared before the run, so its writer can open
// the encoder with a warm-up frame, and begins receiving frames at the run boundary.
class Recording : public ByteSink, public std::enable_shared_from_this<Recording> {
 public:
  Recording(std::shared_ptr<Relay> relay, std::shared_ptr<FramePool> pool, int32_t width, int32_t height,
    int32_t frame_rate, int64_t frequency, size_t queue_capacity)
      : relay_(std::move(relay)), pool_(std::move(pool)), width_(width), height_(height), frame_rate_(frame_rate),
        frequency_(frequency), frames_(queue_capacity) {}

  ~Recording() override {
    frames_.dispose();
    close_handle(output_);
  }

  // Called serially under the camera's sink gate. Only retains the frame.
  void submit(Frame *frame) {
    if (frame->ticks < boundary_ || frame->ticks <= last_submitted_ || capture_failed_.load() || cancelled_.load())
      return;
    if (frames_.submit(frame)) last_submitted_ = frame->ticks;
  }

  void fail_capture() {
    capture_failed_.store(true);
    frames_.complete();
  }

  // Called under the camera's sink gate before this recording becomes the sink.
  bool start(int64_t boundary) {
    if (started_ || cancelled_.load() || sealed_.load()) return false;
    boundary_ = boundary;
    started_ = true;
    return true;
  }

  int32_t set_output(OsHandle handle);
  int32_t begin(int64_t boundary, int64_t now);
  void seal();
  int32_t finish(int32_t timeout_ms, tufreplay_camera_recording_stats *stats);
  void cancel();
  bool wait_writer(int32_t timeout_ms) { return writer_.wait(timeout_ms); }
  void get_stats(tufreplay_camera_recording_stats *stats) const;
  FrameQueue &queue_for_tests() { return frames_; }

  bool write(const void *data, size_t length) override { return write_all(output_, data, length); }

 private:
  static void writer_entry(void *argument);
  void run_writer();
  void detach();

  std::shared_ptr<Relay> relay_;
  std::shared_ptr<FramePool> pool_;
  int64_t boundary_ = INT64_MAX; // Guarded by the camera's sink gate.
  bool started_ = false;         // Guarded by the camera's sink gate.
  const int32_t width_, height_, frame_rate_;
  const int64_t frequency_;
  int64_t last_submitted_ = INT64_MIN;
  FrameQueue frames_;
  std::mutex gate_;
  OsHandle output_ = kInvalidHandle;
  WorkerThread writer_;
  std::atomic<bool> capture_failed_{false}, cancelled_{false}, finished_{false}, sealed_{false};
  std::atomic<bool> writer_finished_{false}, write_failed_{false}, output_closed_early_{false};
  std::atomic<int64_t> written_{0}, first_ticks_{0}, duration_us_{0};
};

} // namespace tufreplay::camera

#endif
