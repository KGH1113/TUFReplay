#ifndef TUFREPLAY_CAMERA_RELAY_HPP
#define TUFREPLAY_CAMERA_RELAY_HPP

// Relay reads the FFmpeg capture process, keeps the latest frame, publishes
// previews, and hands frames to the run's Recording.
#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <deque>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

#include "frames/frames.hpp"
#include "frames/preview.hpp"
#include "platform.hpp"
#include "relay/recording.hpp"
#include "tufreplay_camera.h"

namespace tufreplay::camera {

struct FrameInfo {
  int64_t ticks;
  int32_t width;
  int32_t height;
};

class Relay : public std::enable_shared_from_this<Relay> {
 public:
  explicit Relay(const tufreplay_camera_config &config);
  ~Relay();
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
    std::shared_ptr<Relay> relay;
    void (Relay::*run)();
  };

  static void thread_entry(void *opaque);
  bool start_thread(WorkerThread &thread, void (Relay::*run)());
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
