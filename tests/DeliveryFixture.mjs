import {sealAccount} from "../cloud/delivery.mjs";
let input = "";
for await (const chunk of process.stdin) input+=chunk;
const {key,device,campus,login} = JSON.parse(input);
process.stdout.write(JSON.stringify(await sealAccount(key,device,{
  label:"云端示例",account:login,password:"虚构口令🍂",time:"22:18",campus:campus??undefined
})));
