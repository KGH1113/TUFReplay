pub use serde_json::{Value as V, from_str, json};
pub const VERSION: u32 = 4;
pub type Result<T> = std::result::Result<T, Box<dyn std::error::Error + Send + Sync>>;
pub fn field<'a>(v: &'a V, key: &str) -> Result<&'a str> {
    v[key]
        .as_str()
        .ok_or_else(|| format!("missing {key}").into())
}

pub fn response(result: Result<V>) -> V {
    let mut response = result.unwrap_or_else(|e| json!({"error":e.to_string()}));
    response["ok"] = json!(response["error"].is_null());
    response
}
