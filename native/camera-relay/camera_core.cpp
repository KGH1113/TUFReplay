// CameraCore: reads the FFmpeg capture process's frames and showinfo log, keeps the
// latest frame, publishes throttled previews, and hands frames to the run's Recording.
#include <algorithm>
#include <chrono>
#include <cstring>
#include <new>

#include "camera_core.hpp"
#include "capture_log.hpp"

namespace tufreplay::camera {
namespace {
constexpr size_t kTimestampCapacity = 128;
constexpr size_t kDiagnosticLines = 16;
constexpr size_t kDiagnosticLineLength = 500;
constexpr size_t kMaxLogLine = 64 * 1024;
constexpr int64_t kPreviewIntervalNs = 1'000'000'000LL / 30;
constexpr int32_t kPreviewStopTimeoutMs = 2000;
} // namespace

CameraCore::CameraCore(const tufreplay_camera_config &config)
    : max_width_(config.max_width), max_height_(config.max_height), clock_unix_us_(config.clock_unix_us),
      clock_ticks_(config.clock_ticks), frequency_(config.ticks_frequency),
      pool_capacity_(config.pool_capacity > 0 ? config.pool_capacity : 8),
      timestamp_timeout_ms_(config.timestamp_timeout_ms > 0 ? config.timestamp_timeout_ms : 10000),
      preview_frames_(1) {
  if (config.preview_path != nullptr) preview_path_ = config.preview_path;
  preview_max_width_ = config.preview_max_width;
  preview_max_height_ = config.preview_max_height;
}

CameraCore::~CameraCore() {
  preview_frames_.dispose();
  close_handle(frame_handle_);
  close_handle(log_handle_);
}

// Returns 0 or the stage that failed (see tufreplay_camera_last_create_error).
int32_t CameraCore::open(const tufreplay_camera_config &config) {
  if (max_width_ < 2 || max_height_ < 2 || frequency_ <= 0) return 1;
  if (!duplicate_handle(config.frame_handle, &frame_handle_)) return 2;
  if (!duplicate_handle(config.log_handle, &log_handle_)) return 2;
  if (!preview_path_.empty() && !preview_.open(preview_path_.c_str(), preview_max_width_, preview_max_height_))
    return 3;
  bool started = start_thread(log_thread_, &CameraCore::run_log) && start_thread(frame_thread_, &CameraCore::run_frames);
  return started ? 0 : 4;
}

int32_t CameraCore::wait_ready(int32_t timeout_ms) {
  std::unique_lock<std::mutex> lock(state_gate_);
  auto settled = [this] { return ready_ || error_ != TUFREPLAY_CAMERA_ERROR_NONE; };
  if (timeout_ms < 0)
    state_changed_.wait(lock, settled);
  else
    state_changed_.wait_for(lock, std::chrono::milliseconds(timeout_ms), settled);
  if (error_ != TUFREPLAY_CAMERA_ERROR_NONE) return -1;
  return ready_ ? 1 : 0;
}

void CameraCore::get_state(tufreplay_camera_state *state) {
  std::lock_guard<std::mutex> lock(state_gate_);
  state->ready = ready_ ? 1 : 0;
  state->error = error_;
  state->width = width_;
  state->height = height_;
  state->input_rate_numerator = input_rate_numerator_;
  state->input_rate_denominator = input_rate_denominator_;
  state->frames_captured = frames_captured_.load();
  state->previews_published = previews_published_.load();
}

int32_t CameraCore::diagnostics(char *destination, int32_t capacity) {
  std::lock_guard<std::mutex> lock(state_gate_);
  std::string joined;
  for (const std::string &line : diagnostics_) {
    if (!joined.empty()) joined += " | ";
    joined += line;
  }
  if (destination == nullptr || capacity <= 0) return static_cast<int32_t>(joined.size());
  size_t count = std::min(joined.size(), static_cast<size_t>(capacity));
  std::memcpy(destination, joined.data(), count);
  return static_cast<int32_t>(count);
}

void CameraCore::stop() {
  std::shared_ptr<Recording> sink;
  Frame *latest = nullptr;
  {
    std::lock_guard<std::mutex> lock(sink_gate_);
    if (disposed_) return;
    disposed_ = true;
    sink = std::move(sink_);
    latest = latest_;
    latest_ = nullptr;
  }
  if (sink != nullptr) sink->fail_capture();
  if (latest != nullptr) latest->release();
  fail(TUFREPLAY_CAMERA_ERROR_STOPPED);
  {
    std::lock_guard<std::mutex> lock(timestamp_gate_);
    timestamps_completed_ = true;
    timestamp_changed_.notify_all();
  }
  preview_frames_.dispose();
  // Never unmap while a conversion could still write into the mapping.
  if (preview_thread_.wait(kPreviewStopTimeoutMs)) preview_.close();
}

bool CameraCore::wait_readers(int32_t timeout_ms) {
  int64_t deadline = monotonic_ns() + static_cast<int64_t>(timeout_ms) * 1'000'000;
  if (!log_thread_.wait(timeout_ms)) return false;
  int64_t remaining = std::max<int64_t>(0, (deadline - monotonic_ns()) / 1'000'000);
  return frame_thread_.wait(static_cast<int32_t>(remaining));
}

std::shared_ptr<Recording> CameraCore::prepare(int32_t frame_rate, int32_t queue_capacity) {
  std::lock_guard<std::mutex> lock(sink_gate_);
  if (disposed_ || pool_ == nullptr || error_snapshot() != TUFREPLAY_CAMERA_ERROR_NONE) return nullptr;
  return std::make_shared<Recording>(shared_from_this(), pool_, width_snapshot_, height_snapshot_, frame_rate,
    frequency_, static_cast<size_t>(queue_capacity > 0 ? queue_capacity : 3));
}

bool CameraCore::begin(const std::shared_ptr<Recording> &recording, int64_t boundary, int64_t now) {
  std::lock_guard<std::mutex> lock(sink_gate_);
  if (disposed_ || error_snapshot() != TUFREPLAY_CAMERA_ERROR_NONE || !recording->start(boundary)) return false;
  sink_ = recording;
  // Keep the last complete frame's real capture time when it is recent enough.
  if (latest_ != nullptr && latest_->fresh(now, frequency_)) recording->submit(latest_);
  return true;
}

void CameraCore::detach(const Recording *recording) {
  std::lock_guard<std::mutex> lock(sink_gate_);
  if (sink_.get() == recording) sink_.reset();
}

void CameraCore::thread_entry(void *opaque) {
  std::unique_ptr<ThreadArgument> argument(static_cast<ThreadArgument *>(opaque));
  ((*argument->core).*(argument->run))();
}

bool CameraCore::start_thread(WorkerThread &thread, void (CameraCore::*run)()) {
  auto *argument = new (std::nothrow) ThreadArgument{shared_from_this(), run};
  if (argument == nullptr) return false;
  if (thread.start(&CameraCore::thread_entry, argument)) return true;
  delete argument;
  return false;
}

int32_t CameraCore::error_snapshot() {
  std::lock_guard<std::mutex> lock(state_gate_);
  return error_;
}

void CameraCore::fail(int32_t error) {
  {
    std::lock_guard<std::mutex> lock(state_gate_);
    if (error_ == TUFREPLAY_CAMERA_ERROR_NONE) error_ = error;
    state_changed_.notify_all();
  }
  std::shared_ptr<Recording> sink;
  {
    std::lock_guard<std::mutex> lock(sink_gate_);
    sink = sink_;
  }
  if (sink != nullptr) sink->fail_capture();
}

void CameraCore::record_diagnostic(const char *line, size_t length) {
  std::lock_guard<std::mutex> lock(state_gate_);
  diagnostics_.emplace_back(line, std::min(length, kDiagnosticLineLength));
  while (diagnostics_.size() > kDiagnosticLines) diagnostics_.pop_front();
}

void CameraCore::handle_log_line(const char *line, size_t length) {
  CaptureLogLine parsed = parse_capture_log_line(line, length);
  switch (parsed.kind) {
    case CaptureLogLine::Kind::TimeBase: {
      std::lock_guard<std::mutex> lock(state_gate_);
      if (parsed.has_time_base) {
        time_base_numerator_ = parsed.time_base_numerator;
        time_base_denominator_ = parsed.time_base_denominator;
      }
      if (parsed.has_input_rate) {
        input_rate_numerator_ = parsed.input_rate_numerator;
        input_rate_denominator_ = parsed.input_rate_denominator;
      }
      return;
    }
    case CaptureLogLine::Kind::Other:
      record_diagnostic(line, length);
      return;
    case CaptureLogLine::Kind::ShowinfoOther:
      return;
    case CaptureLogLine::Kind::Frame:
      break;
  }
  int64_t numerator = 0, denominator = 0;
  {
    std::lock_guard<std::mutex> lock(state_gate_);
    numerator = time_base_numerator_;
    denominator = time_base_denominator_;
  }
  if (denominator <= 0) return;
  if (parsed.frame_size_overflow) {
    fail(TUFREPLAY_CAMERA_ERROR_RESOLUTION_UNAVAILABLE);
    return;
  }
  int64_t ticks = 0;
  if (!wall_clock_to_ticks(parsed.pts, numerator, denominator, clock_unix_us_, clock_ticks_, frequency_, &ticks)) {
    fail(TUFREPLAY_CAMERA_ERROR_TIMESTAMP);
    return;
  }
  std::lock_guard<std::mutex> lock(timestamp_gate_);
  if (timestamps_.size() >= kTimestampCapacity) {
    fail(TUFREPLAY_CAMERA_ERROR_FELL_BEHIND);
    return;
  }
  timestamps_.push_back(FrameInfo{ticks, static_cast<int32_t>(parsed.width), static_cast<int32_t>(parsed.height)});
  timestamp_changed_.notify_one();
}

// Always drains stderr until the process exits, so FFmpeg never blocks on it.
void CameraCore::run_log() {
  lower_current_thread_priority();
  std::string line;
  char buffer[4096];
  bool pending_cr = false;
  for (;;) {
    int64_t count = read_some(log_handle_, buffer, sizeof(buffer));
    if (count <= 0) break;
    for (int64_t index = 0; index < count; ++index) {
      char c = buffer[index];
      if (pending_cr) {
        pending_cr = false;
        if (c == '\n') continue;
      }
      if (c == '\r' || c == '\n') {
        handle_log_line(line.data(), line.size());
        line.clear();
        pending_cr = c == '\r';
      } else if (line.size() < kMaxLogLine) {
        line.push_back(c);
      }
    }
  }
  if (!line.empty()) handle_log_line(line.data(), line.size());
  std::lock_guard<std::mutex> lock(timestamp_gate_);
  timestamps_completed_ = true;
  timestamp_changed_.notify_all();
}

bool CameraCore::take_timestamp(FrameInfo *info) {
  std::unique_lock<std::mutex> lock(timestamp_gate_);
  timestamp_changed_.wait_for(lock, std::chrono::milliseconds(timestamp_timeout_ms_),
    [this] { return !timestamps_.empty() || timestamps_completed_; });
  if (timestamps_.empty()) return false;
  *info = timestamps_.front();
  timestamps_.pop_front();
  return true;
}

bool CameraCore::read_exact(uint8_t *destination, size_t length) {
  size_t read = 0;
  while (read < length) {
    int64_t count = read_some(frame_handle_, destination + read, length - read);
    if (count <= 0) return false;
    read += static_cast<size_t>(count);
  }
  return true;
}

bool CameraCore::disposed() {
  std::lock_guard<std::mutex> lock(sink_gate_);
  return disposed_;
}

void CameraCore::run_frames() {
  lower_current_thread_priority();
  Frame *frame = nullptr;
  std::shared_ptr<FramePool> pool;
  while (!disposed()) {
    FrameInfo info{};
    if (!take_timestamp(&info)) {
      if (!disposed()) fail(TUFREPLAY_CAMERA_ERROR_STOPPED_SENDING);
      break;
    }
    if (info.width < 2 || info.height < 2 || info.width > max_width_ || info.height > max_height_
      || (info.width & 1) != 0 || (info.height & 1) != 0) {
      fail(TUFREPLAY_CAMERA_ERROR_RESOLUTION_UNAVAILABLE);
      break;
    }
    if (frame == nullptr) {
      pool = FramePool::create(static_cast<size_t>(info.width) * info.height * 3 / 2, pool_capacity_);
      if (pool == nullptr) {
        fail(TUFREPLAY_CAMERA_ERROR_OUT_OF_MEMORY);
        break;
      }
      frame = pool->try_rent();
      {
        std::lock_guard<std::mutex> lock(state_gate_);
        width_ = info.width;
        height_ = info.height;
      }
      std::lock_guard<std::mutex> lock(sink_gate_);
      if (disposed_) break;
      pool_ = pool;
      width_snapshot_ = info.width;
      height_snapshot_ = info.height;
      start_preview(info.width, info.height);
    } else if (info.width != width_snapshot_ || info.height != height_snapshot_) {
      fail(TUFREPLAY_CAMERA_ERROR_RESOLUTION_CHANGED);
      break;
    }
    if (!read_exact(frame->pixels, pool->byte_count())) {
      if (!disposed()) fail(TUFREPLAY_CAMERA_ERROR_STOPPED_SENDING);
      break;
    }
    if (error_snapshot() != TUFREPLAY_CAMERA_ERROR_NONE) break;
    frame->ticks = info.ticks;
    frames_captured_.fetch_add(1);
    Frame *next = pool->try_rent();
    // Keep draining the device even if every consumer is temporarily busy.
    if (next == nullptr) continue;
    std::shared_ptr<Recording> sink;
    {
      std::lock_guard<std::mutex> lock(sink_gate_);
      if (disposed_) {
        next->release();
        break;
      }
      if (sink_ != nullptr) sink_->submit(frame);
      submit_preview(frame);
      if (latest_ != nullptr) latest_->release();
      latest_ = frame;
      frame = next;
    }
    std::lock_guard<std::mutex> lock(state_gate_);
    if (!ready_) {
      ready_ = true;
      state_changed_.notify_all();
    }
  }
  if (frame != nullptr) frame->release();
}

// Called under the sink gate once the capture size is known.
void CameraCore::start_preview(int32_t width, int32_t height) {
  if (!preview_.is_open()) return;
  FrameSize target = fit_size(width, height, preview_.max_width(), preview_.max_height());
  if (target.width < 1 || !converter_.configure(width, height, target.width, target.height)) return;
  rgba_.assign(converter_.target_bytes(), 0);
  if (!start_thread(preview_thread_, &CameraCore::run_preview)) rgba_.clear();
}

// Never waits on the conversion worker; at most one pending frame, 30 per second.
void CameraCore::submit_preview(Frame *frame) {
  if (rgba_.empty() || !preview_.should_publish()) return;
  int64_t now = monotonic_ns();
  if (last_preview_ns_ != 0 && now - last_preview_ns_ < kPreviewIntervalNs) return;
  if (preview_frames_.submit(frame)) last_preview_ns_ = now;
}

void CameraCore::run_preview() {
  lower_current_thread_priority();
  Frame *frame = nullptr;
  while ((frame = preview_frames_.take()) != nullptr) {
    if (preview_.should_publish()) {
      converter_.convert(frame->pixels, rgba_.data());
      if (preview_.publish(rgba_.data(), converter_.target_width(), converter_.target_height()))
        previews_published_.fetch_add(1);
    }
    frame->release();
  }
}

} // namespace tufreplay::camera
