import {sealAccount} from "../cloud/delivery.mjs";
let input = "";
for await (const chunk of process.stdin) input+=chunk;
const {key,device} = JSON.parse(input);
process.stdout.write(JSON.stringify(await sealAccount(key,device,{
  label:"云端示例",account:"fixture-9012",password:"虚构口令🍂",time:"22:18"
})));
