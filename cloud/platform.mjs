// Device reports are a single Beijing-day snapshot, independent of plan revisions.
const codes = new Set(["ALREADY_TODAY","ALREADY","PROCESSING","SUBMIT_PENDING","SUBMITTED",
  "SUBMIT_UNCONFIRMED","AMBIGUOUS","FAILED","TIMEOUT","AUTH_REQUIRED","UNKNOWN","NOT_OPEN","ENDED","NO_PLAN","CHECK_FAILED","PREPARE_ERROR"]);

export async function report(db, id, hash, row, body, today, {fields, check, fail, reply}) {
  const clear = body?.clear === true;
  check(Number.isSafeInteger(body?.serial) && body.serial>0 && body.serial<=Date.now()+300000);
  if (clear) fields(body,"clear","serial");
  else {
    fields(body,"day","items","serial");
    check(body.day === today && Array.isArray(body.items));
    const ids = new Set(JSON.parse(row.plan).accounts.map(a=>a.id.toLowerCase()));
    for (const item of body.items) {
      fields(item,"id","at","code");
      check(typeof item.id === "string" && /^[a-f0-9]{32}$/.test(item.id) && ids.delete(item.id));
      check(typeof item.at === "string" && /^(?:[01]\d|2[0-3]):[0-5]\d:[0-5]\d$/.test(item.at));
      check(codes.has(item.code));
    }
  }
  // Recheck the device, plan revision, date and suspension in the write. A cleared row
  // contains no date or report data, even if clear is retried after a lost response.
  const saved = await db.prepare(`INSERT INTO device_reports(device_id,day,items,serial)
    SELECT d.id,?,?,? FROM devices d JOIN device_admin a ON a.device_id=d.id
    WHERE d.id=? AND d.device_hash=? AND d.revision=? AND a.disabled=0 AND date('now','+8 hours')=?
    ON CONFLICT(device_id) DO UPDATE SET day=excluded.day,items=excluded.items,serial=excluded.serial
    WHERE excluded.serial>device_reports.serial OR
      (excluded.serial=device_reports.serial AND excluded.day=device_reports.day AND excluded.items=device_reports.items)
    RETURNING device_id`)
    .bind(clear?"":today,clear?"[]":JSON.stringify(body.items),body.serial,id,hash,row.revision,today).first();
  if (!saved) {
    // Conflict recovery is device-only. A revocation, reset or date/revision
    // change while the request was in flight must not disclose any serial.
    const current=await db.prepare(`SELECT r.serial FROM device_reports r
      JOIN devices d ON d.id=r.device_id JOIN device_admin a ON d.id=a.device_id
      WHERE d.id=? AND d.device_hash=? AND d.revision=? AND a.disabled=0 AND date('now','+8 hours')=?
        AND (r.serial>? OR (r.serial=? AND (r.day<>? OR r.items<>?)))`)
      .bind(id,hash,row.revision,today,body.serial,body.serial,clear?"":today,clear?"[]":JSON.stringify(body.items)).first();
    if (current) return reply({error:"report_conflict",serial:current.serial},409);
    fail(409,"refresh_required");
  }
  return reply({ok:true});
}

export function showReport(row, view) {
  if (row.report_day !== view.today || !view.plan) return;
  const ids = new Set(view.plan.accounts.map(a=>a.id.toLowerCase()));
  const items = JSON.parse(row.report_items).filter(i=>ids.has(i.id))
    .map(({id,at,code})=>({id,at,code}));
  view.report = {day:view.today,items};
}

export async function scheduled(_controller, {DB}) {
  const now = Date.now(), expired = new Date(now).toISOString(), cutoff = new Date(now-86400000).toISOString();
  // Operate on the current queue in one SQL statement, even for suspended devices.
  // Keep a non-deliverable receipt for 24 hours after expiry. Never re-serialize
  // ciphertext from a stale read over an acknowledgement or a newer enqueue.
  await DB.prepare(`UPDATE device_delivery SET queue=(
        SELECT json_group_array(json(CASE WHEN json_extract(value,'$.expiresAt')<=?
          THEN json_object('id',json_extract(value,'$.id'),'expiresAt',json_extract(value,'$.expiresAt'),
            'result',coalesce(json_extract(value,'$.result'),'expired')) ELSE value END))
        FROM json_each(device_delivery.queue) WHERE json_extract(value,'$.expiresAt')>?)
      WHERE queue<>'[]' AND EXISTS (SELECT 1 FROM json_each(device_delivery.queue)
        WHERE json_extract(value,'$.expiresAt')<=? OR
          (json_extract(value,'$.expiresAt')<=? AND json_extract(value,'$.envelope') IS NOT NULL))`)
    .bind(expired,cutoff,cutoff,expired).run();
  // A fault in unrelated retention work cannot roll back the ciphertext purge.
  await DB.batch([
    DB.prepare("UPDATE device_reports SET day='',items='[]' WHERE day<>'' AND day<>date('now','+8 hours')"),
    DB.prepare("DELETE FROM admin_sessions WHERE expires_at<=unixepoch()"),
    DB.prepare("DELETE FROM delegated_sessions WHERE expires_at<=unixepoch()"),
    DB.prepare("DELETE FROM delegated_keys WHERE expires_at<=unixepoch()"),
    DB.prepare("DELETE FROM device_history WHERE at<=unixepoch()-2592000")
  ]);
}
