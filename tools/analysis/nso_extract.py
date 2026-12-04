import struct,sys
def lz4(src,usz):
    dst=bytearray(); i=0; n=len(src)
    while i<n:
        t=src[i]; i+=1; l=t>>4
        if l==15:
            while True:
                b=src[i]; i+=1; l+=b
                if b!=255: break
        dst+=src[i:i+l]; i+=l
        if i>=n: break
        off=src[i]|(src[i+1]<<8); i+=2; m=t&15
        if m==15:
            while True:
                b=src[i]; i+=1; m+=b
                if b!=255: break
        m+=4; s=len(dst)-off
        if off>=m: dst+=dst[s:s+m]
        else:
            for k in range(m): dst.append(dst[s+k])
    return bytes(dst)
if __name__=="__main__":
  f=open(sys.argv[1],'rb').read()
  out=bytearray()
  for i,n in enumerate(['text','ro','data']):
      off,mo,sz=struct.unpack_from('<III',f,0x10+i*0x10); fs=struct.unpack_from('<I',f,0x60+i*4)[0]
      seg=lz4(f[off:off+fs],sz)
      out+=b'\0'*(mo-len(out)); out[mo:mo+sz]=seg
      print(n,len(seg),hex(sz),flush=True)
  open(sys.argv[2],'wb').write(out)
