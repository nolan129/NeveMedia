fn main() {
    slint_build::compile("ui/main.slint").expect("Slint UI");
    println!("cargo:rerun-if-changed=../../src/Desktop/Assets/NeveMedia.ico");
    let mut resource = winresource::WindowsResource::new();
    resource.set_icon("../../src/Desktop/Assets/NeveMedia.ico").set("ProductName", "NeveMedia").set("FileDescription", "NeveMedia");
    resource.set_manifest_file("app.manifest");
    resource.compile().expect("Windows resources");
}
