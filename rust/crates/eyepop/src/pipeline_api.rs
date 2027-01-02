use bytes::Bytes;
use reqwest::multipart::{Form, Part};
use serde_json::json;

use crate::http::{Http, Post};
use crate::photo_answer::PhotoAnswer;
use crate::settings::Settings;
use crate::source_options::SetSourceOrigin;
use crate::{Error, ErrorCode};
use crate::{PopInput, SourceOptions};

pub(crate) async fn upload_photo(
    http: &Http,
    settings: &Settings,
    token: String,
    request_json: &str,
    image: Bytes,
) -> Result<PhotoAnswer, Error> {
    let mut url = settings.pipeline_url.clone();
    url.set_path("/api/v1/pipeline");
    url.set_query(None);
    let form = photo_form(request_json, image)?;
    let post = Post {
        url,
        bearer: &token,
        form: Some(form),
    };
    http.post(post).await
}

/// The Pop beside the photo's options, named as a `setSource` names them.
pub(crate) fn photo_request(pop: &PopInput, options: &SourceOptions) -> Result<String, Error> {
    let command = options.set_source("", SetSourceOrigin::default());
    let mut request = serde_json::to_value(command)
        .map_err(|cause| Error::own(ErrorCode::InvalidRequest).caused_by(cause))?;
    if let Some(members) = request.as_object_mut() {
        members.remove("type");
        members.remove("id");
        members.insert("pop".to_owned(), json!(pop));
    }
    Ok(request.to_string())
}

fn photo_form(request_json: &str, image: Bytes) -> Result<Form, Error> {
    let untyped_request_part = Part::text(request_json.to_owned());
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
