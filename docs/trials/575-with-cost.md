# Trial: with_cost in EXPANDFRONTIER (#575)

Prototype on `trial/575-frontier-cost`; merges nowhere. Real Excel 16.0.20817 (taglo-win), 30 Dec 2026.
Function text: 1,268 characters before, 3,015 after. Plain calls ran at the same speed (0.67-0.75 s either way).

## Shapes compared

| Shape | Call | Verdict |
|---|---|---|
| **Two columns from getNext, switch on the end** (built) | `EXPANDFRONTIER(s, LAMBDA(n, FILTER(HSTACK(to, cost), from=n, "")),,,,,TRUE)` | One lookup gives both; a miscounted comma returns hop counts |
| Separate cost function, its presence is the switch | `EXPANDFRONTIER(s, nxt,,,,, LAMBDA(a, b, ...))` | getNext untouched, but every link is looked up twice, and two links between the same places can't be told apart |
| Notice two columns and switch by itself | `EXPANDFRONTIER(s, nxt2)` | Rejected: today any shape is flattened to nodes, so existing calls would change |

A separate function name with the first shape would remove the comma trap. Not built.

## Rules

Zero cost is fine. Negative: #NUM!. Missing, blank, text or error cost, or not exactly two columns: #VALUE!.
Blank, "", #N/A or #CALC! neighbour: no link. Any other error from getNext is returned. Links are one-way.
Unreachable nodes are absent. `max_hops` N: cheapest using at most N steps. `max_depth` hit: #N/A.
Rows come cheapest first.

## Learned on the way

- `links` can't be a LET name holding a LAMBDA: LINKS is an old macro function, and Excel says "too many arguments".
- Version 3: `HSTACK(names, INDEX(range, r, array))` and `IF(z, p, h)` over XLOOKUP results failed until the range was
  wrapped in VSTACK. The existing-tools L5 formula then gave a silent 0; the option gave #VALUE!.
- Deliberate slips: one comma short gives a believable wrong number on 10 Kinds L7 and the Christmas L4-L5, and
  #CALC! on Mind the Gap L5. In the existing way, the pattern `*|2|*` also matches 2 units of fuel (3 wrong of 21).

## Formulas (names are the scratch sheets' ranges)

`existing` and `cost` are the lead's; `blind-*` are two Opus agents' first drafts from the help text alone.

**MtG L5/existing** (122 characters)

```excel
=LET(on,LAMBDA(x,ABS(tm-XLOOKUP(ln&x,ln&st,tm,10^7))),MIN(IF(st=TOROW(st),on(A2)+TOROW(on(B2))+900*(ln<>TOROW(ln)),10^7)))
```

**MtG L5/cost** (218 characters)

```excel
=LET(i,SEQUENCE(ROWS(ln)),r,EXPANDFRONTIER(FILTER(i,st=A2),LAMBDA(n,LET(a,ln=INDEX(ln,n),FILTER(HSTACK(i,IF(a,ABS(tm-INDEX(tm,n)),900)),a+(st=INDEX(st,n))))),,,3,,TRUE),MIN(FILTER(TAKE(r,,-1),INDEX(st,TAKE(r,,1))=B2)))
```

**MtG L6/existing** (278 characters)

```excel
=LET(w,LAMBDA(c,1440*SQRT((sr-ROWNUM(c))^2+(sc-COLNUM(c))^2)),on,LAMBDA(c,BYROW(IF(ln=TOROW(ln),ABS(tm-TOROW(tm)),10^7)+TOROW(w(c)),MIN)),ROUND(MIN(IF(st=TOROW(st),on(A2)+TOROW(on(B2))+900*(ln<>TOROW(ln)),10^7),1440*SQRT((ROWNUM(A2)-ROWNUM(B2))^2+(COLNUM(A2)-COLNUM(B2))^2)),0))
```

**MtG L6/cost** (363 characters)

```excel
=LET(w,LAMBDA(c,1440*SQRT((sr-ROWNUM(c))^2+(sc-COLNUM(c))^2)),i,SEQUENCE(ROWS(ln)),go,w(A2),r,DROP(EXPANDFRONTIER(0,LAMBDA(n,IF(n=0,HSTACK(i,go),LET(a,ln=INDEX(ln,n),FILTER(HSTACK(i,IF(a,ABS(tm-INDEX(tm,n)),900)),a+(st=INDEX(st,n)))))),,,4,,TRUE),1),ROUND(MIN(TAKE(r,,-1)+INDEX(w(B2),TAKE(r,,1)),1440*SQRT((ROWNUM(A2)-ROWNUM(B2))^2+(COLNUM(A2)-COLNUM(B2))^2)),0))
```

**10 Kinds L7/existing** (492 characters)

```excel
=LET(sold,LAMBDA(x,BYROW(--(stock=XLOOKUP(x,it,ic)),SUM)),av,HSTACK(sold(C2),sold(D2),sold(E2)),k,XMATCH(sh,pl),d,INDEX(dst,k,TOROW(k)),s,INDEX(dst,XMATCH(B2,pl),k),i,SEQUENCE(1000,,0),a,INT(i/100)+1,b,MOD(INT(i/10),10)+1,g,MOD(i,10)+1,own,XMATCH(A2&" Shop",sh),q,SEQUENCE(,3),ok,BYROW(INDEX(av,a,q)+INDEX(av,b,q)+INDEX(av,g,q)>0,AND)*((SUM(INDEX(av,own,))=0)+(a=own)+(b=own)+(g=own)>0),BASE(MIN(FILTER(INDEX(s,a)+INDEX(d,a,b)+INDEX(d,b,g),ok))+SUM(XLOOKUP(C2:E2,it,pr)),XLOOKUP(A2,spn,spb)))
```

**10 Kinds L7/cost** (437 characters)

```excel
=LET(sold,LAMBDA(x,BYROW(--(stock=XLOOKUP(x,it,ic)),SUM)),av,HSTACK(sold(C2),sold(D2),sold(E2)),own,av*(sh=A2&" Shop"),can,IF(BYCOL(own,SUM)>0,own,av),r,EXPANDFRONTIER(B2&"|000",LAMBDA(n,LET(b,--MID(TEXTAFTER(n,"|"),{1,2,3},1),HSTACK(sh&"|"&BYROW(--(can+b>0),CONCAT),INDEX(VSTACK(dst),XMATCH(TEXTBEFORE(n,"|"),pl),XMATCH(sh,pl))))),,,,,TRUE),BASE(XLOOKUP("*|111",TAKE(r,,1),TAKE(r,,-1),,2)+SUM(XLOOKUP(C2:E2,it,pr)),XLOOKUP(A2,spn,spb)))
```

**Many Portals L7/existing** (232 characters)

```excel
=LET(r,EXPANDFRONTIER(A2&"|0",LAMBDA(n,LET(c,TEXTBEFORE(n,"|"),u,TEXTAFTER(n,"|"),i,XMATCH(c,pf),IF(u="0",VSTACK(INDEX(pm,i)&"|0",INDEX(pp,i)&"|1"),INDEX(pm,i)&"|1"))),,,,TRUE),MIN(FILTER(TAKE(r,,-1),TEXTBEFORE(TAKE(r,,1),"|")=B2)))
```

**Many Portals L7/cost** (245 characters)

```excel
=LET(r,EXPANDFRONTIER(A2&"|0",LAMBDA(n,LET(c,TEXTBEFORE(n,"|"),u,TEXTAFTER(n,"|"),i,XMATCH(c,pf),IF(u="0",HSTACK(VSTACK(INDEX(pm,i)&"|0",INDEX(pp,i)&"|1"),{1;1}),HSTACK(INDEX(pm,i)&"|1",1)))),,,,,TRUE),XLOOKUP(B2&"|*",TAKE(r,,1),TAKE(r,,-1),,2))
```

**Santa L4/existing** (510 characters)

```excel
=LET(p,XLOOKUP(A2,hn,pc),h,XLOOKUP(A2,hn,hc),r,FIXPOINT("Y10|"&B2&"|0|0",LAMBDA(a,LET(e,EXPANDFRONTIER(a,LAMBDA(n,LET(x,TEXTSPLIT(n,"|"),f,--INDEX(x,2),s,--INDEX(x,3),to,VSTACK(car,IF(s=0,p,h)),d,INDEX(sd,XMATCH(INDEX(x,1),pts),XMATCH(to,pts)),last,SEQUENCE(15)=15,FILTER(to&"|"&IF(last,f-d,B2)&"|"&s+last&"|"&INDEX(x,4)+d*(1+s),(d<=f)*(s<2),""))),,,1),s,SORTBY(e,--TEXTAFTER(e,"|",-1)),k,TEXTBEFORE(s,"|",-1),FILTER(s,XMATCH(k,k)=SEQUENCE(ROWS(k)))))),w,XLOOKUP("*|*|2|*",r,r,"0",2),--TEXTAFTER("|"&w,"|",-1))
```

**Santa L4/cost** (365 characters)

```excel
=LET(p,XLOOKUP(A2,hn,pc),h,XLOOKUP(A2,hn,hc),r,EXPANDFRONTIER("Y10|"&B2&"|0",LAMBDA(n,LET(x,TEXTSPLIT(n,"|"),f,--INDEX(x,2),s,--INDEX(x,3),to,VSTACK(car,IF(s=0,p,h)),d,INDEX(sd,XMATCH(INDEX(x,1),pts),XMATCH(to,pts)),last,SEQUENCE(15)=15,FILTER(HSTACK(to&"|"&IF(last,f-d,B2)&"|"&s+last,d*(1+s)),(d<=f)*(s<2),""))),,,,,TRUE),XLOOKUP("*|2",TAKE(r,,1),TAKE(r,,-1),0,2))
```

**Santa L5/existing** (606 characters)

```excel
=LET(p,XLOOKUP(TOCOL(A2:B2),hn,VSTACK(pc)),h,XLOOKUP(TOCOL(A2:B2),hn,VSTACK(hc)),r,FIXPOINT("Y10|"&C2&"|00|0",LAMBDA(a,LET(e,EXPANDFRONTIER(a,LAMBDA(n,LET(x,TEXTSPLIT(n,"|"),f,--INDEX(x,2),s,INDEX(x,3),z,--MID(s,{1;2},1),to,VSTACK(car,IF(z=0,p,h)),d,INDEX(sd,XMATCH(INDEX(x,1),pts),XMATCH(to,pts)),add,VSTACK(car="",{10;1})*1,FILTER(to&"|"&IF(add,f-d,C2)&"|"&TEXT(s+add,"00")&"|"&INDEX(x,4)+d*(1+SUM(--(z=1))),(d<=f)*VSTACK(car<>"",z<2),""))),,,1),s,SORTBY(e,--TEXTAFTER(e,"|",-1)),k,TEXTBEFORE(s,"|",-1),FILTER(s,XMATCH(k,k)=SEQUENCE(ROWS(k)))))),w,XLOOKUP("*|*|22|*",r,r,"0",2),--TEXTAFTER("|"&w,"|",-1))
```

**Santa L5/cost** (461 characters)

```excel
=LET(p,XLOOKUP(TOCOL(A2:B2),hn,VSTACK(pc)),h,XLOOKUP(TOCOL(A2:B2),hn,VSTACK(hc)),r,EXPANDFRONTIER("Y10|"&C2&"|00",LAMBDA(n,LET(x,TEXTSPLIT(n,"|"),f,--INDEX(x,2),s,INDEX(x,3),z,--MID(s,{1;2},1),to,VSTACK(car,IF(z=0,p,h)),d,INDEX(sd,XMATCH(INDEX(x,1),pts),XMATCH(to,pts)),add,VSTACK(car="",{10;1})*1,FILTER(HSTACK(to&"|"&IF(add,f-d,C2)&"|"&TEXT(s+add,"00"),d*(1+SUM(--(z=1)))),(d<=f)*VSTACK(car<>"",z<2),""))),,,,,TRUE),XLOOKUP("*|22",TAKE(r,,1),TAKE(r,,-1),0,2))
```

**helper/ten** (137 characters)

```excel
=REDUCE(IF(SEQUENCE(20)=SEQUENCE(,20),0,IF(ISNUMBER(dst),dst,1E9)),SEQUENCE(20),LAMBDA(d,k,LET(t,INDEX(d,0,k)+INDEX(d,k,0),IF(t<d,t,d))))
```

**Santa L4/blind-cost** (606 characters)

```excel
=LET(tank,B2,
 pp,XMATCH(XLOOKUP(A2,hn,pc),pts),
 hh,XMATCH(XLOOKUP(A2,hn,hc),pts),
 k,SEQUENCE(ROWS(pts)),
 isCar,ISNUMBER(XMATCH(pts,car)),
 isStop,isCar+(k=hh)>0,
 fromP,TOCOL(CHOOSEROWS(sd,pp)),
 res,EXPANDFRONTIER(XMATCH("Y10",pts),LAMBDA(node,LET(
   n,MAX(node),
   u,MOD(n,100),
   leg,TOCOL(CHOOSEROWS(sd,u)),
   toP,INDEX(sd,u,pp),
   IF(n<100,
     VSTACK(
       HSTACK(IF(isCar*(leg<=tank),k,""),leg),
       HSTACK(IF(isStop*(toP+fromP<=tank),k+100,""),toP+2*fromP)),
     HSTACK(IF(isStop*(leg<=tank),k+100,""),2*leg)))),
   ,,,,TRUE),
 XLOOKUP(hh+100,CHOOSECOLS(res,1),CHOOSECOLS(res,2),0))
```

**Santa L4/blind-existing** (575 characters)

```excel
=LET(tank,B2,
 pp,XMATCH(XLOOKUP(A2,hn,pc),pts),
 hh,XMATCH(XLOOKUP(A2,hn,hc),pts),
 big,1000000,
 k,SEQUENCE(ROWS(pts)),
 isCar,ISNUMBER(XMATCH(pts,car)),
 leg,IF(sd<=tank,sd,big),
 fromStart,REDUCE(IF(pts="Y10",0,big),SEQUENCE(15),LAMBDA(v,i,
   IF(isCar,TRANSPOSE(BYCOL(v+leg,LAMBDA(x,MIN(x)))),v))),
 toHouse,REDUCE(IF(k=hh,0,big),SEQUENCE(15),LAMBDA(v,i,
   IF(isCar,BYROW(leg+TRANSPOSE(v),LAMBDA(x,MIN(x))),v))),
 toP,INDEX(sd,,pp),
 fromP,INDEX(sd,pp,),
 total,fromStart+toP+2*(fromP+TRANSPOSE(toHouse)),
 best,MIN(IF(toP+fromP<=tank,total,big)),
 IF(best<big,best,0))
```

**10 Kinds L7/blind-cost** (536 characters)

```excel
=LET(own,A2&" Shop",
 ics,XLOOKUP(C2:E2,it,ic),
 bits,REDUCE(0,{1,2,3},LAMBDA(a,k,LET(v,MMULT(--EXACT(stock,INDEX(ics,k)),SEQUENCE(16,,1,0))>0,a+2^(k-1)*IF(XLOOKUP(own,sh,v,FALSE),sh=own,v)))),
 buy,XLOOKUP(pl,sh,bits,0),
 st,XMATCH(B2,pl),
 res,EXPANDFRONTIER(st*10+INDEX(buy,st),LAMBDA(n,LET(m,MAX(n),d,INDEX(dst,INT(m/10),0),FILTER(HSTACK(SEQUENCE(20)*10+BITOR(MOD(m,10),buy),TOCOL(d)),TOCOL(ISNUMBER(d)),""))),,,,,TRUE),
 walk,XLOOKUP(7,MOD(TAKE(res,,1),10),TAKE(res,,-1)),
 BASE(walk+SUM(XLOOKUP(C2:E2,it,pr)),XLOOKUP(A2,spn,spb)))
```

**10 Kinds L7/blind-existing** (450 characters)

```excel
=LET(own,A2&" Shop",
 pen,DROP(REDUCE(0,XLOOKUP(C2:E2,it,ic),LAMBDA(a,e,LET(v,BYROW(EXACT(stock,e),LAMBDA(z,OR(z))),HSTACK(a,XLOOKUP(pl,sh,IF(XLOOKUP(own,sh,v,FALSE),IF(sh=own,0,1E9),IF(v,0,1E9)),1E9))))),,1),
 start,IF(pl=B2,0,1E9),
 walk,MIN(MAP({123;132;213;231;312;321},LAMBDA(q,MIN(REDUCE(start,{1,2,3},LAMBDA(w,i,TOCOL(BYCOL(w+$AZ$2#,LAMBDA(z,MIN(z))))+INDEX(pen,0,--MID(q,i,1)))))))),
 BASE(walk+SUM(XLOOKUP(C2:E2,it,pr)),XLOOKUP(A2,spn,spb)))
```

**A plain list of weighted links** (from, to, cost)

```excel
=EXPANDFRONTIER("A",LAMBDA(n,FILTER(HSTACK(to,cost),from=n,"")),,,,,TRUE)
=LET(nd,UNIQUE(TOCOL(HSTACK(from,to))),d,REDUCE(IF(nd="A",0,9^9),nd,LAMBDA(d,k,MAP(nd,d,LAMBDA(x,y,MIN(y,IF(to=x,XLOOKUP(from,nd,d)+cost,9^9)))))),FILTER(HSTACK(nd,d),d<9^9))
```
