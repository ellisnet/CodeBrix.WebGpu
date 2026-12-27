//! Compiling WGSL and writing it with each back end.

use naga::valid::{Capabilities, ModuleInfo, ValidationFlags, Validator};
use naga::Module;

/// Parses and validates, or gives the whole chain of messages.
pub fn compile_with(source: &str, capabilities: Capabilities) -> Result<(Module, ModuleInfo), String> {
    let mut options = naga::front::wgsl::Options::new();
    options.capabilities = capabilities;
    let module = naga::front::wgsl::Frontend::new_with_options(options)
        .parse(source)
        .map_err(|e| e.emit_to_string(source))?;
    let info = Validator::new(ValidationFlags::all(), capabilities)
        .validate(&module)
        .map_err(|e| e.emit_to_string(source))?;
    Ok((module, info))
}

pub fn compile(source: &str) -> Result<(Module, ModuleInfo), String> {
    compile_with(source, Capabilities::all())
}

pub fn msl((module, info): &(Module, ModuleInfo)) -> String {
    let options = naga::back::msl::Options {
        lang_version: (2, 4),
        fake_missing_bindings: true,
        zero_initialize_workgroup_memory: false,
        ..Default::default()
    };
    naga::back::msl::write_string(module, info, &options, &Default::default()).unwrap().0
}

pub fn hlsl((module, info): &(Module, ModuleInfo)) -> String {
    let options = naga::back::hlsl::Options {
        shader_model: naga::back::hlsl::ShaderModel::V6_2,
        fake_missing_bindings: true,
        zero_initialize_workgroup_memory: false,
        ..Default::default()
    };
    let pipeline_options = Default::default();
    let mut text = String::new();
    naga::back::hlsl::Writer::new(&mut text, &options, &pipeline_options)
        .write(module, info, None)
        .unwrap();
    text
}

pub fn glsl((module, info): &(Module, ModuleInfo), stage: naga::ShaderStage) -> String {
    let options = naga::back::glsl::Options {
        version: naga::back::glsl::Version::Desktop(450),
        ..Default::default()
    };
    let pipeline_options = naga::back::glsl::PipelineOptions {
        shader_stage: stage,
        entry_point: "main".into(),
        multiview: None,
    };
    let mut text = String::new();
    naga::back::glsl::Writer::new(&mut text, module, info, &options, &pipeline_options, Default::default())
        .unwrap()
        .write()
        .unwrap();
    text
}

/// The opcodes of a module's instructions.
pub fn spirv_opcodes((module, info): &(Module, ModuleInfo)) -> Vec<u32> {
    let options = naga::back::spv::Options { lang_version: (1, 3), ..Default::default() };
    let words = naga::back::spv::write_vec(module, info, &options, None).unwrap();
    let mut opcodes = Vec::new();
    let mut at = 5;
    while at < words.len() {
        opcodes.push(words[at] & 0xFFFF);
        at += (words[at] >> 16) as usize;
    }
    opcodes
}

/// Compares a text with expected/<name>, or writes that file (run.sh --update).
pub fn expect(name: &str, text: &str) {
    if let Ok(folder) = std::env::var("NAGA_TESTS_UPDATE") {
        std::fs::write(std::path::Path::new(&folder).join(name), text).unwrap();
        return;
    }
    let path = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("expected").join(name);
    let expected = std::fs::read_to_string(&path).unwrap_or_else(|e| panic!("{}: {e}", path.display()));
    for (number, (ours, theirs)) in text.lines().zip(expected.lines()).enumerate() {
        assert_eq!(ours, theirs, "expected/{name}, line {}", number + 1);
    }
    assert_eq!(text.lines().count(), expected.lines().count(), "expected/{name}: number of lines");
}
