// Static Embind adapters for the pinned WebAssembly interface. No dynamic JS evaluation.
function createJsInvoker(types,member,returns,isAsync){
  if(isAsync)throw Error('Unsupported asynchronous binding');
  const stack=usesDestructorStack(types);
  return function(name,error,invoke,fn,destroy,read,instance,...convert){
    return function(...params){
      const pending=stack?[]:null, args=[fn];
      if(member)args.push(instance(pending,this));
      for(let i=0;i<types.length-2;i++)args.push(convert[i](pending,params[i]));
      let value;
      try{value=invoke(...args)}
      finally{
        if(pending)destroy(pending);
        else{
          let j=types.length-2;
          for(let i=member?1:2;i<types.length;i++){
            if(types[i].destructorFunction!==null)convert[j++](args[i-(member?0:1)]);
          }
        }
      }
      return returns?read(value):undefined;
    };
  };
}
// ---- emval ----
var invokerFunction=function(handle,method,dtors,ptr){
  const args=argFromPtr.map((read,i)=>read(ptr+8*i));
  const obj=kind===3?null:Emval.toValue(handle);
  let result;
  switch(kind){
    case 0:result=obj(...args);break;
    case 1:result=obj[getStringOrSymbol(method)](...args);break;
    case 2:result=Reflect.construct(obj,args);break;
    case 3:result=args[args.length-1];break;
    default:throw Error('Invalid dispatch kind');
  }
  if(!retType.isVoid)return emval_returnValue(toReturnWire,dtors,result);
};
