#![windows_subsystem="windows"]
slint::include_modules!();
use raw_window_handle::{HasWindowHandle,RawWindowHandle};
use std::{ffi::{c_char,c_void,CString},ptr::null_mut,time::{SystemTime,UNIX_EPOCH,Duration},cell::RefCell,rc::Rc,io::Write};
type H=*mut c_void;
#[link(name="user32")] extern "system" { fn CreateWindowExW(e:u32,c:*const u16,t:*const u16,s:u32,x:i32,y:i32,w:i32,h:i32,p:H,m:H,i:H,l:H)->H; fn SetWindowPos(h:H,a:H,x:i32,y:i32,w:i32,hh:i32,f:u32)->i32; fn PostMessageW(h:H,m:u32,w:usize,l:isize)->i32; }
#[link(name="kernel32")] extern "system" { fn LoadLibraryW(n:*const u16)->H; fn GetProcAddress(h:H,n:*const c_char)->H; }
#[repr(C)] struct Pmc{cb:u32,pf:u32,peakws:usize,ws:usize,a:usize,b:usize,c:usize,d:usize,pagefile:usize,e:usize,private_:usize}
#[link(name="psapi")] extern "system" { fn GetProcessMemoryInfo(h:H,p:*mut Pmc,cb:u32)->i32; }
fn w(s:&str)->Vec<u16>{s.encode_utf16().chain([0]).collect()}
fn now()->u128{SystemTime::now().duration_since(UNIX_EPOCH).unwrap().as_millis()}
#[repr(C)] struct Ev{id:i32,err:i32,ud:u64,data:H}
macro_rules! f{($l:expr,$n:literal,$t:ty)=>{std::mem::transmute::<H,$t>(GetProcAddress($l as H,concat!($n,"\0").as_ptr() as _))}}
thread_local!{static LOG:RefCell<String>=RefCell::new(String::new());}
fn mark(n:&str){LOG.with(|l|l.borrow_mut().push_str(&format!("{}\t{}\t0\t{}\n",std::process::id(),now(),n)));}
fn main(){unsafe{
 mark("main");
 let args:Vec<String>=std::env::args().collect(); let hold=std::env::var("NM_HOLD").is_ok();
 let exe=std::env::current_exe().unwrap(); let dll=w(exe.with_file_name("libmpv-2.dll").to_str().unwrap());
 let pre=std::thread::spawn(move||LoadLibraryW(dll.as_ptr()) as usize);
 let ui=Main::new().unwrap(); mark("ui_created"); ui.show().unwrap(); mark("windowShown");
 let child=Rc::new(RefCell::new(0usize)); let mpv=Rc::new(RefCell::new(0usize)); let lib=Rc::new(RefCell::new(0usize)); let pre=RefCell::new(Some(pre));
 let weak=ui.as_weak(); let c2=child.clone();
 let place=Rc::new(move||{ let u=weak.unwrap(); let s=u.window().scale_factor(); let c=*c2.borrow(); if c!=0{ SetWindowPos(c as H,null_mut(),(u.get_vx()*s) as i32,(u.get_vy()*s) as i32,(u.get_vw()*s) as i32,(u.get_vh()*s) as i32,0x14);} });
 let p2=place.clone(); ui.on_geometry(move||p2());
 let weak=ui.as_weak(); let t=slint::Timer::default(); let (c3,m3,l3)=(child.clone(),mpv.clone(),lib.clone()); let done:RefCell<Option<u128>>=RefCell::new(None); let typed=std::cell::Cell::new(false);
 t.start(slint::TimerMode::Repeated,Duration::from_millis(4),move||{ let u=weak.unwrap();
  if *m3.borrow()==0{ let wh=u.window().window_handle(); let Ok(h)=wh.window_handle() else{return}; let RawWindowHandle::Win32(h)=h.as_raw() else{return}; let parent=h.hwnd.get() as H; mark("hwnd");
   let c=CreateWindowExW(0,w("static").as_ptr(),w("v").as_ptr(),0x54000000,0,0,10,10,parent,null_mut(),null_mut(),null_mut()); *c3.borrow_mut()=c as usize; place();
   let l=pre.borrow_mut().take().unwrap().join().unwrap(); *l3.borrow_mut()=l; mark("mpv_create(dll)");
   let create=f!(l,"mpv_create",extern "C" fn()->H); let opt=f!(l,"mpv_set_option_string",extern "C" fn(H,*const c_char,*const c_char)->i32); let init=f!(l,"mpv_initialize",extern "C" fn(H)->i32); let cmd=f!(l,"mpv_command",extern "C" fn(H,*const *const c_char)->i32);
   let m=create(); let hw=(c as isize).to_string();
   for (k,v) in [("config","no"),("terminal","no"),("osc","no"),("idle","yes"),("keep-open","yes"),("hwdec","auto-safe"),("wid",hw.as_str()),("vo","gpu"),("gpu-api","d3d11")]{let(k,v)=(CString::new(k).unwrap(),CString::new(v).unwrap());opt(m,k.as_ptr(),v.as_ptr());}
   init(m); let p=CString::new(args[1].as_str()).unwrap(); let lf=CString::new("loadfile").unwrap(); let a=[lf.as_ptr(),p.as_ptr(),null_mut()]; cmd(m,a.as_ptr()); *m3.borrow_mut()=m as usize; return; }
  let wait=f!(*l3.borrow(),"mpv_wait_event",extern "C" fn(H,f64)->*const Ev);
  loop{ let e=&*wait(*m3.borrow() as H,0.0); if e.id==0{break;} if e.id==8{mark("file_loaded");} if e.id==21&&done.borrow().is_none(){mark("FIRST_FRAME");*done.borrow_mut()=Some(now());} }
  let d=*done.borrow(); if let Some(t0)=d{ let el=now()-t0;
   if hold && el>400 && !typed.get(){ typed.set(true); u.invoke_focus_edit(); let wh=u.window().window_handle(); let RawWindowHandle::Win32(h)=wh.window_handle().unwrap().as_raw() else{return}; let p=h.hwnd.get() as H;
     // Unikey-style Telex: base letters, then BACKSPACE + replacement characters as VK_PACKET unicode input ("tiếng Việt đường")
     let ch=|c:char|{PostMessageW(p,0x100,0xE7,1);PostMessageW(p,0x102,c as usize,1);PostMessageW(p,0x101,0xE7,0xC0000001u32 as i32 as isize);}; let bs=||{PostMessageW(p,0x100,8,0x000E0001);PostMessageW(p,0x102,8,0x000E0001);PostMessageW(p,0x101,8,0xC00E0001u32 as i32 as isize);};
     for c in "tie".chars(){ch(c)} bs(); ch('ê'); for c in "ng".chars(){ch(c)} bs();bs();bs(); for c in "ếng Vie".chars(){ch(c)} bs(); ch('ê'); ch('t'); bs();bs(); for c in "ệt d".chars(){ch(c)} bs(); for c in "đường".chars(){ch(c)} }
   if el>if hold{6000}else{700}{ let mut x:Pmc=std::mem::zeroed(); x.cb=std::mem::size_of::<Pmc>() as u32; GetProcessMemoryInfo(-1isize as H,&mut x,x.cb); mark(&format!("ws_mb={}",x.ws/1048576)); mark(&format!("priv_mb={}",x.private_/1048576)); mark(&format!("typed={}",u.get_typed().replace(' ',"_")));
    if let Ok(lp)=std::env::var("NM_PERF_LOG"){ LOG.with(|l|std::fs::OpenOptions::new().create(true).append(true).open(lp).unwrap().write_all(l.borrow().as_bytes()).unwrap()); } std::process::exit(0);} } });
 slint::run_event_loop().unwrap();
}}
