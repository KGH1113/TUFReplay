#ifndef TUFREPLAY_CAMERA_CORE_HPP
#define TUFREPLAY_CAMERA_CORE_HPP

// The relay behind tufreplay_camera.h: CameraCore reads the capture process, and
// a Recording streams one run's frames to its encoder.
#include <atomic>
#include <climits>
#include <condition_variable>
#include <cstdint>
#include <deque>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

#include "frames.hpp"
#include "matroska_writer.hpp"
#include "platform.hpp"
#include "preview.hpp"
#include "tufreplay_camera.h"

namespace tufreplay::camera {

struct FrameInfo {
  int64_t ticks;
  int32_t width;
  int32_t height;
};

class CameraCore;

// One run's encoder stream. It is prepared before the run, so its writer can open
// the encoder with a warm-up frame, and begins receiving frames at the run boundary.
class Recording : public ByteSink, public std::enable_shared_from_this<Recording> {
 public:
  Recording(std::shared_ptr<CameraCore> core, std::shared_ptr<FramePool> pool, int32_t width, int32_t height,
    int32_t frame_rate, int64_t frequency, size_t queue_capacity)
      : core_(std::move(core)), pool_(std::move(pool)), width_(width), height_(height), frame_rate_(frame_rate),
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

  std::shared_ptr<CameraCore> core_;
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

class CameraCore : public std::enable_shared_from_this<CameraCore> {
 public:
  explicit CameraCore(const tufreplay_camera_config &config);
  ~CameraCore();
  // Returns 0 or the stage that failed (see tufreplay_camera_last_create_error).
  int32_t open(const tufreplay_camera_config &config);
  int32_t wait_ready(int32_t timeout_ms);
  void get_state(tufreplay_camera_state *state);
  int32_t diagnostics(char *destination, int32_t capacity);
  void stop();
  bool wait_readers(int32_t timeout_ms);
  std::shared_ptr<Recording> prepare(int32_t frame_rate, int32_t queue_capacity);
  bool begin(const std::shared_ptr<Recording> &recording, int64_t boundary, int64_t now);
  void detach(const Recording *recording);

 private:
  // Each thread owns a reference, so the relay outlives a reader still blocked on
  // a pipe after the managed side has released its handle.
  struct ThreadArgument {
    std::shared_ptr<CameraCore> core;
    void (CameraCore::*run)();
  };

  static void thread_entry(void *opaque);
  bool start_thread(WorkerThread &thread, void (CameraCore::*run)());
  int32_t error_snapshot();
  void fail(int32_t error);
  void record_diagnostic(const char *line, size_t length);
  void handle_log_line(const char *line, size_t length);
  void run_log();
  bool take_timestamp(FrameInfo *info);
  bool read_exact(uint8_t *destination, size_t length);
  bool disposed();
  void run_frames();
  void start_preview(int32_t width, int32_t height);
  void submit_preview(Frame *frame);
  void run_preview();

  const int32_t max_width_, max_height_;
  const int64_t clock_unix_us_, clock_ticks_, frequency_;
  const int32_t pool_capacity_, timestamp_timeout_ms_;
  std::string preview_path_;
  int32_t preview_max_width_ = 0, preview_max_height_ = 0;

  OsHandle frame_handle_ = kInvalidHandle, log_handle_ = kInvalidHandle;
  WorkerThread log_thread_, frame_thread_, preview_thread_;

  std::mutex state_gate_;
  std::condition_variable state_changed_;
  bool ready_ = false;
  int32_t error_ = TUFREPLAY_CAMERA_ERROR_NONE;
  int32_t width_ = 0, height_ = 0;
  int64_t time_base_numerator_ = 0, time_base_denominator_ = 0;
  int64_t input_rate_numerator_ = 0, input_rate_denominator_ = 0;
  std::deque<std::string> diagnostics_;
  std::atomic<int64_t> frames_captured_{0}, previews_published_{0};

  std::mutex timestamp_gate_;
  std::condition_variable timestamp_changed_;
  std::deque<FrameInfo> timestamps_;
  bool timestamps_completed_ = false;

  std::mutex sink_gate_;
  bool disposed_ = false;
  std::shared_ptr<FramePool> pool_;
  int32_t width_snapshot_ = 0, height_snapshot_ = 0;
  std::shared_ptr<Recording> sink_;
  Frame *latest_ = nullptr;

  PreviewTarget preview_;
  PreviewConverter converter_;
  std::vector<uint8_t> rgba_;
  FrameQueue preview_frames_;
  int64_t last_preview_ns_ = 0;
};

} // namespace tufreplay::camera

#endif
