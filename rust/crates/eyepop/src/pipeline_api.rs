use bytes::Bytes;
use reqwest::multipart::{Form, Part};
use serde_json::json;

use crate::PopInput;
use crate::http::{Http, Post};
use crate::photo_answer::PhotoAnswer;
use crate::settings::Settings;
use crate::{Error, ErrorCode};

pub(crate) async fn upload_photo(
    http: &Http,
    settings: &Settings,
    token: String,
    pop: &PopInput,
    image: Bytes,
) -> Result<PhotoAnswer, Error> {
    let mut url = settings.pipeline_url.clone();
    url.set_path("/api/v1/pipeline");
    url.set_query(None);
    let form = photo_form(pop, image)?;
    let post = Post {
        url,
        bearer: &token,
        form: Some(form),
        timeout: settings.request_timeout,
    };
    http.post(post).await
}

fn photo_form(pop: &PopInput, image: Bytes) -> Result<Form, Error> {
    let request_json = json!({ "pop": pop }).to_string();
    let untyped_request_part = Part::text(request_json);
    let request_part = typed(untyped_request_part, "application/json")?;
    let image_length = image.len() as u64;
    let image_body = reqwest::Body::from(image);
    let unnamed_image_part = Part::stream_with_length(image_body, image_length).file_name("image");
    let image_part = typed(unnamed_image_part, "image/*")?;
    let form = Form::new().part("request", request_part);
    let complete_form = form.part("image", image_part);
    Ok(complete_form)
}

fn typed(part: Part, content_type: &str) -> Result<Part, Error> {
    part.mime_str(content_type).map_err(unsupported_type)
}

fn unsupported_type(cause: reqwest::Error) -> Error {
    Error::own(ErrorCode::InvalidRequest).caused_by(cause)
}
