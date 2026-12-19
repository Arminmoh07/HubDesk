const fs=require("fs"),vm=require("vm"),assert=require("assert")
let events={},out=[],element={style:{},getContext:()=>({}),width:1280,height:720,addEventListener:(k,v)=>events[k]=v,setPointerCapture(){}}
let ctx={performance,innerWidth:1024,innerHeight:600,window:{},document:{getElementById:()=>element},history:{replaceState(){}},location:{hostname:"127.0.0.1",hash:"#"+'A'.repeat(64)},WebSocket:class{readyState=1;send(m){out.push(m)}}}
vm.runInNewContext(fs.readFileSync("receiver.html","utf8").split("<script>")[1].split("</script>")[0]+";socket.onmessage({data:JSON.stringify({touch:true})})",ctx)
function input(type,pointerId,clientX,clientY){events['pointer'+type]({pointerId,clientX,clientY,preventDefault(){}})}
input("down",20,512,1);input("down",20,512,300);input("down",40,1024,588);input("move",20,-10,900);input("up",20,0,588);input("cancel",40,900,300)
assert.equal(out.shift(),"ready")
assert.deepStrictEqual(out.slice(0,3).map(m=>JSON.parse(m)),[{kind:"down",id:1,x:.5,y:.5},{kind:"down",id:2,x:1,y:1},{kind:"move",id:1,x:0,y:1}])
assert.equal(out.length,5)
console.log("Receiver letterbox, edge, two-pointer and clamping checks passed")
