// 该函数也作为独立函数嵌入同源管理页，不能引用 Worker 的闭包或日志。
// JWE Compact，RFC 7518 §5.2。浏览器只需要设备公钥，服务端只接收密文。
export async function sealAccount(deliveryKey, device, data) {
  const {n,e,kid} = deliveryKey;
  const {subtle} = crypto;
  const utf8 = s => new TextEncoder().encode(s);
  const random = size => crypto.getRandomValues(new Uint8Array(size));
  const hex = bytes => Array.from(new Uint8Array(bytes), b=>b.toString(16).padStart(2,"0")).join("");
  const encode = bytes => btoa(String.fromCharCode(...new Uint8Array(bytes))).replaceAll("+","-").replaceAll("/","_").replace(/=+$/,"");
  if (!/^[A-Za-z0-9_-]{512}$/.test(n) || e!=="AQAB" || hex(await subtle.digest("SHA-256",utf8(n)))!==kid)
    throw new Error("设备公钥校验失败");
  const key = await subtle.importKey("jwk",{kty:"RSA",n,e},{name:"RSA-OAEP",hash:"SHA-256"},false,["encrypt"]);
  if (key.algorithm.modulusLength !== 3072) throw new Error("设备公钥无效");
  const id = hex(random(16)), secret = random(64), iv = random(16);
  const header = encode(utf8(JSON.stringify({alg:"RSA-OAEP-256",enc:"A256CBC-HS512",kid})));
  const {label,account,password,time,campus} = data;
  const plain = utf8(JSON.stringify({label,account,password,time,campus,device,id,issued:Date.now()}));
  try {
    const wrapped = await subtle.encrypt({name:"RSA-OAEP"},key,secret);
    const aes = await subtle.importKey("raw",secret.subarray(32),"AES-CBC",false,["encrypt"]);
    const cipher = new Uint8Array(await subtle.encrypt({name:"AES-CBC",iv},aes,plain));
    const mac = await subtle.importKey("raw",secret.subarray(0,32),{name:"HMAC",hash:"SHA-512"},false,["sign"]);
    const input = new Uint8Array(header.length+iv.length+cipher.length+8);
    input.set(utf8(header));
    input.set(iv,header.length);
    input.set(cipher,header.length+iv.length);
    new DataView(input.buffer).setUint32(input.length-4,header.length*8,false);
    const tag = new Uint8Array(await subtle.sign("HMAC",mac,input)).subarray(0,32);
    return {id,kid,envelope:[header,encode(wrapped),encode(iv),encode(cipher),encode(tag)].join(".")};
  } finally {
    secret.fill(0);
    plain.fill(0);
  }
}

function activeItems(row) {
  const now=Date.now();
  return JSON.parse(row.queue).filter(i=>Date.parse(i.expiresAt)>now-86400000)
    .map(i=>Date.parse(i.expiresAt)>now ? i :
      {id:i.id,expiresAt:i.expiresAt,result:i.result ?? "expired"});
}

export function deliveryView(row, view) {
  const suffixes = JSON.parse(row.suffixes);
  for (const account of view.plan?.accounts ?? []) {
    if (suffixes[account.id]) account.suffix = suffixes[account.id];
  }
  if (!row.kid) return view;
  const items = activeItems(row);
  view.deliveryKey = {n:row.modulus,e:"AQAB",kid:row.kid};
  view.pending = items.filter(i=>!i.result).map(({id,expiresAt})=>({id,expiresAt}));
  view.receipts = items.filter(i=>i.result).map(({id,expiresAt,result})=>({id,expiresAt,result}));
  return view;
}

const guard = " FROM devices d JOIN device_admin a ON d.id=a.device_id WHERE d.id=? AND d.revision=? AND a.generation=?";

// 与管理页其他写入共用同一个版本检查，登录状态由 mutate 在最终写入时复核。
export async function queueAccount(db, mutate, action, id, revision, generation, body, {check,fail}) {
  check(typeof body.id==="string" && /^[a-f0-9]{32}$/.test(body.id));
  const row = await db.prepare("SELECT kid,queue FROM device_delivery WHERE device_id=?").bind(id).first();
  if (!row?.kid || !revision) fail(409,"refresh_required");
  const items = activeItems(row);
  const index = items.findIndex(i=>i.id===body.id);
  const adding = action==="accounts";
  if (adding) {
    if (body.kid!==row.kid || index!==-1 || items.filter(i=>!i.result).length>=20) fail(409,"refresh_required");
    const {envelope} = body;
    check(typeof envelope==="string" && envelope.length<4096);
    const header = btoa(JSON.stringify({alg:"RSA-OAEP-256",enc:"A256CBC-HS512",kid:row.kid})).replace(/=+$/,"");
    check(envelope.startsWith(header+".") && /^[\w-]{512}\.[\w-]{22}\.[\w-]{22,3000}\.[\w-]{43}$/.test(envelope.slice(header.length+1)));
    items.push({id:body.id,envelope,format:body.format,expiresAt:new Date(Date.now()+86400000).toISOString()});
  } else {
    if (index<0 || items[index].result) fail(409,"refresh_required");
    items.splice(index,1);
  }
  return mutate("UPDATE device_delivery SET queue=? WHERE device_id=? AND EXISTS(SELECT 1" + guard +
    (adding ? " AND a.disabled=0" : "") + ")","device_id",JSON.stringify(items),id,id,revision,generation);
}

export async function delivery(request,db,id,tools) {
  const {reply,fail,check,fields,readJson,bearerHash,tokenHash}=tools;
  if (request.method!=="POST") fail(405,"method_not_allowed");
  const hash=await bearerHash(request);
  const body=await readJson(request);
  const row=await db.prepare("SELECT d.plan,d.revision,a.generation,m.* FROM devices d JOIN device_admin a ON d.id=a.device_id "+
    "JOIN device_delivery m ON d.id=m.device_id WHERE d.id=? AND d.device_hash=? AND a.disabled=0").bind(id,hash).first();
  if (!row) fail(401,"unauthorized");
  const stamp=row.generation+"."+row.revision;
  const items=activeItems(row);
  // A legacy desktop rejects extra plaintext fields and would acknowledge a
  // valid delivery as rejected. Keep the head queued until a compatible poll.
  const head=items.find(i=>!i.result);
  const item=head && (head.format===undefined || (head.format===2 && request.headers.get("X-Fzu-Delivery")==="2")) ? head : null;
  if (body && typeof body==="object" && !Array.isArray(body) && !Object.keys(body).length) {
    return reply({stamp,kid:row.kid,suffixes:JSON.parse(row.suffixes),item,cleanup:JSON.stringify(items)!==row.queue});
  }
  fields(body,"stamp","n","suffixes","ack");
  if (stamp!==body.stamp || !row.revision) fail(409,"refresh_required");
  const {n,suffixes,ack}=body;
  check(typeof n==="string" && (!n || /^[A-Za-z0-9_-]{512}$/.test(n)));
  const kid=n ? await tokenHash(n) : "";
  check(suffixes && typeof suffixes==="object" && !Array.isArray(suffixes));
  const ids=new Set(JSON.parse(row.plan).accounts.map(a=>a.id));
  for (const [key,suffix] of Object.entries(suffixes))
    check(ids.has(key) && typeof suffix==="string" && /^[A-Za-z0-9]{4}$/.test(suffix));
  if (ack!==null) {
    fields(ack,"id","result");
    check(["added","duplicate","rejected"].includes(ack.result) && kid && kid===row.kid);
    if (!item || item.id!==ack.id) fail(409,"refresh_required");
    delete item.envelope;
    item.result=ack.result;
  }
  // 更换设备公钥或关闭接收时旧密文立即失效。回执只保留最近 20 条。
  const queue=kid===row.kid ? [...items.filter(i=>i.result).slice(-20),...items.filter(i=>!i.result)] : [];
  const updated=await db.prepare("UPDATE device_delivery SET modulus=?,kid=?,suffixes=?,queue=? WHERE device_id=? "+
    "AND EXISTS(SELECT 1"+guard+" AND d.device_hash=? AND a.disabled=0) RETURNING device_id")
    .bind(n,kid,JSON.stringify(suffixes),JSON.stringify(queue),id,id,row.revision,row.generation,hash).first();
  if (!updated) fail(409,"refresh_required");
  return reply({ok:true});
}
