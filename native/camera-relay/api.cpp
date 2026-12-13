// The tufreplay_camera.h C ABI over Relay and Recording.
#include <memory>
#include <new>

#include "relay/relay.hpp"
#include "tufreplay_camera.h"

namespace tufreplay::camera {
namespace {
struct CameraHandle {
  std::shared_ptr<Relay> relay;
};

struct RecordingHandle {
  std::shared_ptr<Recording> recording;
};
} // namespace
} // namespace tufreplay::camera

using tufreplay::camera::Relay;
using tufreplay::camera::CameraHandle;
using tufreplay::camera::RecordingHandle;

extern "C" {
uint32_t tufreplay_camera_abi_version(void) { return TUFREPLAY_CAMERA_ABI_VERSION; }

namespace {
thread_local int32_t t_create_error = 0;
thread_local int32_t t_create_system_error = 0;
} // namespace

void *tufreplay_camera_create(const tufreplay_camera_config *config) {
  t_create_error = 1;
  t_create_system_error = 0;
  if (config == nullptr) return nullptr;
  auto relay = std::make_shared<Relay>(*config);
  t_create_error = relay->open(*config);
  if (t_create_error != 0) {
    t_create_system_error = tufreplay::camera::last_system_error();
    relay->stop();
    return nullptr;
  }
  return new (std::nothrow) CameraHandle{std::move(relay)};
}

int32_t tufreplay_camera_last_create_error(int32_t *system_error) {
  if (system_error != nullptr) *system_error = t_create_system_error;
  return t_create_error;
}

int32_t tufreplay_camera_wait_ready(void *camera, int32_t timeout_ms) {
  auto *handle = static_cast<CameraHandle *>(camera);
  return handle == nullptr ? -1 : handle->relay->wait_ready(timeout_ms);
}

void tufreplay_camera_get_state(void *camera, tufreplay_camera_state *state) {
  auto *handle = static_cast<CameraHandle *>(camera);
  if (handle != nullptr && state != nullptr) handle->relay->get_state(state);
}

int32_t tufreplay_camera_get_diagnostics(void *camera, char *destination, int32_t capacity) {
  auto *handle = static_cast<CameraHandle *>(camera);
  return handle == nullptr ? 0 : handle->relay->diagnostics(destination, capacity);
}

void tufreplay_camera_stop(void *camera) {
  auto *handle = static_cast<CameraHandle *>(camera);
  if (handle != nullptr) handle->relay->stop();
}

int32_t tufreplay_camera_destroy(void *camera, int32_t timeout_ms) {
  auto *handle = static_cast<CameraHandle *>(camera);
  if (handle == nullptr) return 1;
  handle->relay->stop();
  // Reader threads own a reference and end when the process exits; a reader that
  // is still blocked keeps the relay alive instead of reading freed memory.
  bool ended = handle->relay->wait_readers(timeout_ms);
  delete handle;
  return ended ? 1 : 0;
}

void *tufreplay_camera_recording_prepare(void *camera, int32_t frame_rate, int32_t queue_capacity) {
  auto *handle = static_cast<CameraHandle *>(camera);
  if (handle == nullptr || frame_rate < 1) return nullptr;
  auto recording = handle->relay->prepare(frame_rate, queue_capacity);
  if (recording == nullptr) return nullptr;
  return new (std::nothrow) RecordingHandle{std::move(recording)};
}

int32_t tufreplay_camera_recording_begin(void *recording, int64_t boundary_ticks, int64_t now_ticks) {
  auto *handle = static_cast<RecordingHandle *>(recording);
  return handle == nullptr ? TUFREPLAY_CAMERA_ERROR_INVALID_ARGUMENT
                           : handle->recording->begin(boundary_ticks, now_ticks);
}

int32_t tufreplay_camera_recording_set_output(void *recording, int64_t output_handle) {
  auto *handle = static_cast<RecordingHandle *>(recording);
  return handle == nullptr ? TUFREPLAY_CAMERA_ERROR_INVALID_ARGUMENT : handle->recording->set_output(output_handle);
}

void tufreplay_camera_recording_get_stats(void *recording, tufreplay_camera_recording_stats *stats) {
  auto *handle = static_cast<RecordingHandle *>(recording);
  if (handle != nullptr) handle->recording->get_stats(stats);
}

void tufreplay_camera_recording_seal(void *recording) {
  auto *handle = static_cast<RecordingHandle *>(recording);
  if (handle != nullptr) handle->recording->seal();
}

int32_t tufreplay_camera_recording_finish(void *recording, int32_t timeout_ms, tufreplay_camera_recording_stats *stats) {
  auto *handle = static_cast<RecordingHandle *>(recording);
  return handle == nullptr ? 1 : handle->recording->finish(timeout_ms, stats);
}

void tufreplay_camera_recording_cancel(void *recording) {
  auto *handle = static_cast<RecordingHandle *>(recording);
  if (handle != nullptr) handle->recording->cancel();
}

int32_t tufreplay_camera_recording_destroy(void *recording, int32_t timeout_ms) {
  auto *handle = static_cast<RecordingHandle *>(recording);
  if (handle == nullptr) return 1;
  handle->recording->cancel();
  bool ended = handle->recording->wait_writer(timeout_ms);
  delete handle;
  return ended ? 1 : 0;
}
} // extern "C"
