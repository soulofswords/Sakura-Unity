// All coordinates are measured in the supplied 2688 x 1512 sheet, top left origin.
float4 _Pose, _Look, _Lip, _Dress, _Style, _Locks, _Torso;
float _Master, _Covered;

float2 masterPosition(float2 p)
{
    float2 q=(p-float2(687,804))*float2(.000409,-.000409);
    // Continue the shoulder slope down to the native lapel without stretching the face.
    q.y -= .026*smoothstep(1250,1440,p.y);
    q.x *= 1-.073*smoothstep(1250,1450,p.y);
    float body=smoothstep(1040,1440,p.y);
    float atSide=smoothstep(158,387,abs(p.x-687));
    float s=1-.56*_Dress.y-.26*_Dress.z;
    float2 head=q*(1+.028*_Dress.y);
    float roll=.153*_Pose.z;
    float2 center=float2(0,-.064);
    head-=center;
    head=float2(head.x*cos(roll)-head.y*sin(roll),head.x*sin(roll)+head.y*cos(roll))+center;
    head.x+=_Pose.x*lerp(.018,.006,atSide)+_Locks.x*.006*atSide;
    head.y+=_Pose.y*.014+_Pose.x*.004*(p.x-687)/420;
    head.y+=.006*_Dress.y+.002*_Dress.z;
    float2 torso=float2(q.x*s,(q.y+.119)*s-.119);
    torso+=float2(.009*_Torso.z,.005*_Torso.w+.002*_Torso.y);
    float2 pos=lerp(head,torso,body);
    pos.x+=.017*_Pose.w + _Torso.x*.007*(.28-pos.y);
    pos.y+=.007*_Torso.x*pos.x;
    return pos+float2(0,.731);
}
half3 page(float2 p)
{
    return tex2D(_Sheet,float2(p.x/2688,1-p.y/1512)).rgb;
}
float oval(float2 q,float2 size)
{
    return 1-smoothstep(.83,1,length(q/size));
}
float frame(float2 q)
{
    float2 a=abs(q/float2(91,73));
    float d=pow(pow(a.x,2.36)+pow(a.y,2.36),1/2.36);
    return (1-smoothstep(.064,.137,abs(d-1)));
}
half3 eyeArt(float2 p,half3 col,float side,float openness)
{
    float2 ctr=float2(side>0?808:564,804);
    float2 q=(p-ctr)*float2(side,1);
    float2 v=q;
    float shut=saturate(1-openness);
    float aperture=oval(q-float2(3,-3),float2(82,50));
    float2 lens=q-float2(0,19);
    float inner=length(lens/float2(90,73));
    if (_Style.x>.7 && _Style.z<.15)
        aperture=max(aperture,1-smoothstep(.878,.942,inner));
    // Move the iris inside the lash contour. Do not pull the frame along with gaze.
    float2 shift=_Look.zw*float2(13*side,-7);
    float2 irisPos=q-shift;
    if(abs(q.x)<77 && q.y>-28 && q.y<33 && dot(shift,shift)>.001)
    {
        float disk=1-smoothstep(35,38,length(irisPos));
        half3 iris=page(ctr+irisPos*float2(side,1));
        half3 sclera=lerp(half3(.99,.955,.94),half3(.52,.38,.39),smoothstep(2,29,-q.y));
        col=lerp(col,lerp(sclera,iris,disk),oval(q,float2(62,32))*saturate(length(shift)*.51));
    }
    if(shut>.001)
    {
        // The right-hand examples share a common pupil centre. Use one
        // rescaled example per lid state and mirror only the facing direction.
        float2 local=clamp(float2(q.x*1.75,q.y*1.75),float2(-140,-112),float2(140,92));
        float2 patch=float2(1990,567)+local;
        float2 closed=float2(2398,564)+local;
        half3 mid=page(patch-float2(shift.x,0)*oval(local,float2(68,22)));
        half3 end=page(closed);
        float w=smoothstep(0,.5,shut);
        float2 patchMask = float2(q.x/85,(q.y+10)/53);
        col=lerp(col,lerp(mid,end,smoothstep(.5,.99,shut)),w*aperture*(1-smoothstep(.87,1.09,length(patchMask))));
    }
    return col;
}
half3 lips(float2 p,half3 col)
{
    float2 q=p-float2(686,972);
    float amount=saturate(_Lip.x);
    float slant=saturate(abs(_Lip.z)*2);
    float2 local=q*float2(_Lip.z<0?-1:1,1);
    half3 smirk=page(float2(1998,910)+local*1.52);
    col=lerp(col,smirk,oval(q,float2(68,29))*slant);
    if(amount>.001)
    {
        float2 at=float2(2412,914);
        float2 size=float2(1.26+.38*_Lip.w-.12*_Lip.y,1.16/max(.12,amount));
        float2 part=(q-float2(_Lip.z*7,amount*6))*size;
        half3 talking=page(at+part);
        float boundary=oval(part,float2(99,64));
        half3 base=page(float2(p.x,945));
        col=lerp(col,base,oval(q,float2(64,23))*smoothstep(0,.18,amount));
        col=lerp(col,talking,boundary*smoothstep(.0,.11,amount));
    }
    return col;
}
half4 masterArt(float2 p)
{
    float side=p.x<686?-1:1;
    float2 d=p-float2(687,804);
    float outer=smoothstep(157,332,abs(d.x));
    p.x-=_Locks.y*6*(1-smoothstep(665,794,p.y))*(1-outer);
    p.x-=outer*_Locks.x*12*smoothstep(840,1430,p.y);
    p.x -= _Style.w * 3 * oval(p-float2(926,602),float2(140,155));
    float2 e=p-float2(side>0?808:564,804);
    p.y+=oval(e+float2(0,94),float2(101,38))*10*(side>0?_Locks.w:_Locks.z);
    half4 source=tex2D(_Sheet,float2(p.x/2688,1-p.y/1512));
    half3 c=source.rgb;
    float a=source.a;
    if(p.y<337 || p.y>1464 || p.x<84 || p.x>1288) a=0;
    if(p.y>1070)
    {
        float cut=1080+abs(d.x)*.32;
        float fade=max(_Dress.y,max(_Dress.z,saturate(_Dress.x)));
        // Lapel follows the native V, with a short overlap inside the dark fabric.
        float across=abs(d.x);
        float stop=lerp(1460-min(184,across*.443)+(64-0.32*max(0,across-456))*smoothstep(385,443,across),cut,fade);
        a*=1-smoothstep(stop-lerp(lerp(37,9,smoothstep(380,449,across)),32,fade),stop,p.y);
        a*=1-smoothstep(548,603,abs(d.x));
    }
    if(p.y>475 && p.y<722 && p.x>838)
    {
        float mask=oval(p-float2(939,599),float2(117,137));
        half3 bare=page(float2(1374-p.x,p.y));
        c=lerp(c,bare,mask*(1-saturate(_Style.y)));
    }
    if(p.y>734 && p.y<929)
    {
        float2 lens=p-float2(side>0?809:563,823);
        float wire=frame(lens);
        float2 regionCoord=float2(abs(d.x),p.y);
        bool bareEyes=_Style.x<.5 || _Style.z>.5;
        float bridge=oval(p-float2(686,820),float2(47,38));
        float hinge=oval(float2(abs(d.x)-225,d.y+10),float2(19,17));
        float region=max(wire,max(bridge,hinge));
        float lower=saturate(_Style.z);
        if(bareEyes)
        {
            float2 delta=float2(e.x*side,e.y);
            float2 range=(delta-float2(-1,16))/float2(103,90);
            float mask=1-smoothstep(.955,1.13,length(range));
            float bridgeCover=oval(p-float2(686,819),float2(58,48));
            float h=oval(float2(abs(d.x)-219,d.y+9),float2(26,27));
            half3 flesh=lerp(half3(.99,.823,.705),half3(.965,.636,.555),smoothstep(26,102,e.y));
            float2 local=delta*float2(1.94,1.94);
            float2 g=float2(1574,551)+local;
            half3 makeup=page(clamp(g,float2(1420,375),float2(1742,653)));
            float field=oval(delta-float2(6,-6),float2(87,59));
            half3 bare=lerp(flesh,makeup,field);
            c=lerp(c,bare,max(mask,bridgeCover));
            float strand = smoothstep(206,211,abs(d.x)+.08*(800-p.y));
            half3 hair = page(float2(687+side*(246+max(0,abs(d.x)-220)),p.y));
            c=lerp(c,hair,saturate(h+mask)*strand);
            c=lerp(c,flesh,(1-strand)*h*(1-field));
            float tip=1-smoothstep(0,3,abs(d.x+5-.21*(p.y-788))-max(0,18-.44*(p.y-780)));
            c=lerp(c,page(float2(687+d.x*.62,762+.38*(p.y-762))),tip*(1-smoothstep(794,824,p.y))*smoothstep(760,788,p.y));
        }
        if(abs(e.x)<84 && abs(e.y)<54)
            c=eyeArt(p,c,side,side>0?_Look.y:_Look.x);
        if(lower>.5 && _Style.x>0)
        {
            float2 offset=float2(0,lower*29);
            float2 l=lens-offset;
            float2 xy=abs(l/float2(91,73));
            float radius=pow(pow(xy.x,2.36)+pow(xy.y,2.36),1/2.36);
            float distanceToGold=abs(radius-1)*80;
            float bridgeY=p.y-offset.y-798-.008*d.x*d.x;
            distanceToGold=min(distanceToGold,max(abs(bridgeY),abs(d.x)-31));
            float2 hingeLocal=float2(abs(d.x)-218,p.y-offset.y-800);
            float hingeEdge=max(abs(hingeLocal.x)-11,abs(hingeLocal.y)-6);
            distanceToGold=min(distanceToGold,hingeEdge+3);
            half3 gold=lerp(half3(.44,.21,.063),half3(1,.85,.46),.5+.5*cos(.11*l.y+.013*l.x));
            gold=lerp(gold,half3(.115,.032,.016),smoothstep(1.6,2.9,distanceToGold));
            c=lerp(c,gold,(1-smoothstep(3,4,distanceToGold))*_Style.x);
        }
    }
    if(abs(d.x)<90 && abs(p.y-976)<73)
        c=lips(p,c);
    return half4(c*a,a);
}
