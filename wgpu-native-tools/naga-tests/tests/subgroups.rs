//! WGSL's subgroups (patches 0033 to 0037).

mod support;

use naga::valid::Capabilities;
use support::*;

const COMPUTE: &str = include_str!("../shaders/subgroups-compute.wgsl");
const STRUCT: &str = include_str!("../shaders/subgroups-struct.wgsl");
const FRAGMENT: &str = include_str!("../shaders/subgroups-fragment.wgsl");

/// A compute shader with `statements` in it; `v` is an f32, `u` a u32, `i` an i32.
fn shader(statements: &str) -> String {
    format!(
        "enable subgroups;
override id: i32 = 1;
override delta: u32 = 1u;
@group(0) @binding(0) var<storage, read_write> out: array<f32>;
@compute @workgroup_size(4, 4)
fn main(@builtin(local_invocation_index) u: u32) {{
    let i = i32(u);
    let v = f32(u);
    {statements}
}}
"
    )
}

fn accepts(statements: &str) {
    if let Err(message) = compile(&shader(statements)) {
        panic!("refused: {statements}\n{message}");
    }
}

fn refuses(statements: &str, expected: &str) {
    match compile(&shader(statements)) {
        Ok(_) => panic!("accepted: {statements}"),
        Err(message) => assert!(message.contains(expected), "{statements}\n{message}"),
    }
}

#[test]
fn msl_text() {
    expect("subgroups-compute.metal", &msl(&compile(COMPUTE).unwrap()));
    expect("subgroups-struct.metal", &msl(&compile(STRUCT).unwrap()));
    expect("subgroups-fragment.metal", &msl(&compile(FRAGMENT).unwrap()));
}

#[test]
fn hlsl_text() {
    expect("subgroups-compute.hlsl", &hlsl(&compile(COMPUTE).unwrap()));
    expect("subgroups-struct.hlsl", &hlsl(&compile(STRUCT).unwrap()));
    expect("subgroups-fragment.hlsl", &hlsl(&compile(FRAGMENT).unwrap()));
}

#[test]
fn glsl_text() {
    let compute = COMPUTE.replace("enable f16;", "").replace("f16(", "f32(").replace("vec2h(", "vec2f(");
    expect("subgroups-compute.comp", &glsl(&compile(&compute).unwrap(), naga::ShaderStage::Compute));
    expect("subgroups-fragment.frag", &glsl(&compile(FRAGMENT).unwrap(), naga::ShaderStage::Fragment));
}

#[test]
fn spirv_has_every_operation() {
    let opcodes = spirv_opcodes(&compile(COMPUTE).unwrap());
    // OpGroupNonUniform*: Elect 333, All 334, Any 335, BroadcastFirst 338, Ballot 339, Shuffle 345 (also for
    // subgroupBroadcast), ShuffleXor 346, ShuffleUp 347, ShuffleDown 348, IAdd 349, FAdd 350, IMul 351, SMin 353,
    // UMin 354, SMax 356, UMax 357, FMax 358, BitwiseAnd 359, BitwiseOr 360, BitwiseXor 361, QuadBroadcast 365,
    // QuadSwap 366
    for opcode in [
        333, 334, 335, 338, 339, 345, 346, 347, 348, 349, 350, 351, 353, 354, 356, 357, 358, 359, 360, 361, 365, 366,
    ] {
        assert!(opcodes.contains(&opcode), "opcode {opcode}");
    }
}

#[test]
fn the_directive_needs_the_capability_and_the_operations_do_not_need_the_directive() {
    let without = COMPUTE.replace("enable subgroups;", "");
    assert!(compile(&without).is_ok());
    let message = compile_with(FRAGMENT, Capabilities::all() - Capabilities::SUBGROUP).unwrap_err();
    assert!(message.contains("subgroups"), "{message}");
    let message = compile("enable subgroup_size_control;").unwrap_err();
    assert!(message.contains("not yet implemented"), "{message}");
}

#[test]
fn an_invocation_id_is_an_i32_or_a_u32() {
    for index in ["0", "0u", "0i", "127", "i32(5)", "2 + 3"] {
        accepts(&format!("out[u] = subgroupBroadcast(v, {index}) + subgroupShuffle(v, {index});"));
    }
    accepts("out[u] = subgroupShuffle(v, i) + subgroupShuffle(v, u) + subgroupShuffle(v, id);");
    accepts("out[u] = quadBroadcast(v, 0) + quadBroadcast(v, 1u) + quadBroadcast(v, 3i);");
    refuses("out[u] = subgroupShuffle(v, 1.0);", "u32");
    refuses("out[u] = subgroupShuffle(v, v);", "u32");
}

#[test]
fn a_delta_or_mask_is_a_u32() {
    for function in ["subgroupShuffleUp", "subgroupShuffleDown", "subgroupShuffleXor"] {
        for delta in ["1", "1u", "u", "delta", "127"] {
            accepts(&format!("out[u] = {function}(v, {delta});"));
        }
        refuses(&format!("out[u] = {function}(v, i);"), "u32");
        refuses(&format!("out[u] = {function}(v, 1i);"), "u32");
        refuses(&format!("out[u] = {function}(v, 128);"), "must be less than 128");
        refuses(&format!("out[u] = {function}(v, -1);"), "u32");
    }
}

#[test]
fn a_broadcast_takes_a_constant() {
    for index in ["u", "i", "id"] {
        refuses(&format!("out[u] = subgroupBroadcast(v, {index});"), "const-expression");
        refuses(&format!("out[u] = quadBroadcast(v, {index});"), "const-expression");
    }
}

#[test]
fn a_constant_index_is_in_range() {
    refuses("out[u] = subgroupBroadcast(v, 128);", "must be less than 128");
    refuses("out[u] = subgroupBroadcast(v, -1i);", "must be less than 128");
    refuses("out[u] = subgroupShuffle(v, 128u);", "must be less than 128");
    refuses("out[u] = subgroupShuffle(v, -1);", "u32");
    refuses("out[u] = quadBroadcast(v, 4);", "must be less than 4");
}

#[test]
fn an_override_index_is_in_range_when_the_pipeline_is_created() {
    for (statements, name) in [
        ("out[u] = subgroupShuffle(v, id);", "id"),
        ("out[u] = subgroupShuffleUp(v, delta);", "delta"),
    ] {
        let (module, info) = compile(&shader(statements)).unwrap();
        for (value, allowed) in [(1.0, true), (127.0, true), (128.0, false), (-1.0, false)] {
            let mut constants = naga::back::PipelineConstants::default();
            constants.insert(name.into(), value);
            let result = naga::back::pipeline_constants::process_overrides(&module, &info, None, &constants);
            assert_eq!(result.is_ok(), allowed, "{statements} with {value}");
        }
    }
}

#[test]
fn arguments_have_the_types_of_the_standard() {
    accepts("out[u] = f32(subgroupAdd(1)) + subgroupAdd(1.5) + f32(subgroupAnd(3));");
    refuses("let x = subgroupAdd(true);", "invalid type");
    refuses("let x = subgroupAnd(v);", "invalid type");
    refuses("let x = subgroupAll(1u);", "invalid type");
    refuses("let x = subgroupBroadcast(true, 0);", "invalid type");
    refuses("let x = subgroupElect(true);", "argument");
    refuses("subgroupElect();", "");
    refuses("subgroupAdd(v);", "");
}

#[test]
fn the_uniformity_diagnostic_can_be_filtered_everywhere() {
    let filter = "@diagnostic(off, subgroup_uniformity)";
    let call = "out[u] = subgroupAdd(v);";
    accepts(&format!("{filter} {{ {call} }}"));
    accepts(&format!("{filter} if v > 1.0 {{ {call} }} else {filter} {{ {call} }}"));
    accepts(&format!("if v > 1.0 {filter} {{ {call} }}"));
    accepts(&format!("{filter} for (var n = 0; n < 2; n++) {{ {call} }}"));
    accepts(&format!("{filter} while v > 100.0 {filter} {{ {call} }}"));
    accepts(&format!("{filter} loop {filter} {{ {call} continuing {filter} {{ break if true; }} }}"));
    accepts(&format!("{filter} switch u {filter} {{ case 1, {filter} {{ {call} }} default: {{ }} }}"));
    refuses(&format!("{filter} let x = 1;"), "expected statement");
    refuses("@diagnostic(off, derivative_uniformity) if v > 1.0 { }", "not yet implemented");
    let on_function = shader(call).replace("@compute", &format!("{filter} @compute"));
    assert!(compile(&on_function).is_ok());
}

#[test]
fn the_other_writers_know_the_operations() {
    let compute = compile(COMPUTE).unwrap();
    let wgsl = naga::back::wgsl::write_string(&compute.0, &compute.1, naga::back::wgsl::WriterFlags::empty()).unwrap();
    assert!(wgsl.contains("subgroupElect()"));
    let dot = naga::back::dot::write(&compute.0, Some(&compute.1), Default::default()).unwrap();
    assert!(dot.contains("SubgroupElect"));
}
