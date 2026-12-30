// Read-only suggestions between two registered views. No CAD dependencies or persistent IDs.
using System;
using System.Collections.Generic;

namespace PlotNib {
    /// <summary>
    /// A measured opening in a caller-verified floor / axis / facade scope.
    /// Divisions are ascending distances from the left edge divided by width.
    /// An empty array means verified absence of mullions. Null means unknown.
    /// </summary>
    public sealed class WindowSpan {
        public string Scope {get; private set;}
        public double Left {get; private set;}
        public double Right {get; private set;}
        public string Units {get; private set;}
        public bool Visible {get; private set;}
        public bool Complete {get; private set;}
        public bool Mirrored {get; private set;}
        readonly double[] divisions;
        public double[] Divisions { get {return divisions==null ? null : (double[])divisions.Clone();} }

        public WindowSpan(string scope,double left,double right,double[] divisions,
            string units="mm",bool visible=true,bool complete=true,bool mirrored=false) {
            Scope=scope; Left=left; Right=right; Units=units;
            Visible=visible; Complete=complete; Mirrored=mirrored;
            this.divisions=divisions==null ? null : (double[])divisions.Clone();
        }

        internal static bool Finite(double value) {return !Double.IsNaN(value) && !Double.IsInfinity(value);}
        // A hidden or otherwise uncertain opening with known boundaries still
        // participates in collision detection. It cannot become a suggestion.
        internal bool Located {
            get {
                return Units=="mm" && !String.IsNullOrWhiteSpace(Scope) && Scope.Trim()==Scope
                    && Finite(Left) && Finite(Right) && Right>Left && Finite(Right-Left);
            }
        }
        public bool Usable {
            get {
                if(!Located || !Visible || !Complete || Mirrored || divisions==null)return false;
                double previous=0;
                foreach(double ratio in divisions) {
                    if(!Finite(ratio) || ratio<=previous || ratio>=1)return false;
                    previous=ratio;
                }
                return true;
            }
        }
        internal bool SameDivisions(WindowSpan other) {
            if(divisions.Length!=other.divisions.Length)return false;
            for(int i=0;i<divisions.Length;i++)
                if(Math.Abs(divisions[i]-other.divisions[i])>0.00001)return false;
            return true;
        }

        /// <summary>
        /// Convert view coordinates to station distances along a registered axis.
        /// Origin is project station zero in this view. Axis points toward positive
        /// project stations. Divisions run from start to end in the input view.
        /// View reversal is normalized. A mirrored block still requires review.
        /// </summary>
        public static WindowSpan Project(string scope,double originX,double originY,double axisX,double axisY,
            double startX,double startY,double endX,double endY,double[] divisions,
            string units="mm",bool visible=true,bool complete=true,bool mirrored=false) {
            double scale=Math.Max(Math.Abs(axisX),Math.Abs(axisY));
            if(!Finite(scale) || scale==0 || !Finite(originX) || !Finite(originY)
                || !Finite(startX) || !Finite(startY) || !Finite(endX) || !Finite(endY))
                return new WindowSpan(scope,0,0,null,units,visible,false,mirrored);
            double x=axisX/scale, y=axisY/scale, length=Math.Sqrt(x*x+y*y);
            x/=length; y/=length;
            double a=(startX-originX)*x+(startY-originY)*y;
            double b=(endX-originX)*x+(endY-originY)*y;
            double transverse=(endY-startY)*x-(endX-startX)*y;
            if(!Finite(transverse) || Math.Abs(transverse)>0.01)complete=false;
            if(a<=b)return new WindowSpan(scope,a,b,divisions,units,visible,complete,mirrored);
            double[] reverse=null;
            if(divisions!=null) {
                reverse=new double[divisions.Length];
                for(int i=0;i<reverse.Length;i++)reverse[i]=1-divisions[reverse.Length-1-i];
            }
            return new WindowSpan(scope,b,a,reverse,units,visible,complete,mirrored);
        }
    }

    public sealed class WindowPair {
        // Indices refer only to this call's input lists. Deltas are front minus plan, in mm.
        public int Plan {get; private set;}
        public int Front {get; private set;}
        public double LeftDelta {get; private set;}
        public double RightDelta {get; private set;}
        public double WidthDelta {get {return RightDelta-LeftDelta;}}
        public bool DivisionChanged {get; private set;}
        internal WindowPair(int i,int j,WindowSpan a,WindowSpan b) {
            Plan=i; Front=j;
            LeftDelta=b.Left-a.Left; RightDelta=b.Right-a.Right;
            DivisionChanged=!a.SameDivisions(b);
        }
    }

    public sealed class WindowMatchResult {
        public WindowPair[] Exact {get; private set;}
        public WindowPair[] Review {get; private set;}
        public string[] PlanStatus {get; private set;}
        public string[] FrontStatus {get; private set;}
        internal WindowMatchResult(string[] p,string[] f,WindowPair[] pairs) {
            PlanStatus=p; FrontStatus=f;
            var exact=new List<WindowPair>();
            var review=new List<WindowPair>();
            foreach(WindowPair pair in pairs)if(pair!=null) {
                if(p[pair.Plan]==WindowMatching.Exact)exact.Add(pair);
                else review.Add(pair);
            }
            Exact=exact.ToArray(); Review=review.ToArray();
        }
    }

    public static class WindowMatching {
        public const string Exact="exact", Review="review", Ambiguous="ambiguous",
            Unsupported="unsupported", Blocked="blocked", Unmatched="unmatched";

        sealed class Entry {
            internal readonly WindowSpan Value;
            internal readonly int Index;
            internal readonly bool Usable;
            internal int Rank, Hits;
            internal Entry Sole;
            internal Entry(WindowSpan v,int index) {Value=v; Index=index; Usable=v.Usable;}
        }
        sealed class Group {
            internal readonly List<Entry> Plan=new List<Entry>(), Front=new List<Entry>();
        }

        static string[] Collect(IList<WindowSpan> input,bool plan,Dictionary<string,Group> groups) {
            var states=new string[input.Count];
            for(int i=0;i<states.Length;i++) {
                WindowSpan span=input[i];
                states[i]=Unsupported;
                if(span==null || !span.Located)continue;
                Group group;
                if(!groups.TryGetValue(span.Scope,out group))groups.Add(span.Scope,group=new Group());
                var item=new Entry(span,i);
                (plan ? group.Plan : group.Front).Add(item);
                if(item.Usable)states[i]=Unmatched;
            }
            return states;
        }

        // A sweep over left edges with a Fenwick tree over right edges. Counting
        // avoids enumerating a quadratic number of coincident or repeated windows.
        // The XOR of the ranks recovers the sole item only when the count is one.
        sealed class ActiveEdges {
            readonly int[] counts, ranks;
            readonly Entry[] order;
            internal ActiveEdges(List<Entry> entries) {
                order=entries.ToArray();
                Array.Sort(order,(a,b)=>a.Value.Right.CompareTo(b.Value.Right));
                for(int i=0;i<order.Length;i++)order[i].Rank=i;
                counts=new int[order.Length+1]; ranks=new int[order.Length+1];
            }
            internal void Update(int rank,int delta) {
                for(int k=rank+1;k<counts.Length;k+=k&-k) {
                    counts[k]+=delta;
                    ranks[k]^=rank;
                }
            }
            // Lower bound is inclusive, upper bound exclusive. Use differences
            // in both directions so the reverse sweep makes identical decisions.
            int Bound(double right,double limit,bool upper) {
                int lo=0, hi=order.Length;
                while(lo<hi) {
                    int mid=lo+(hi-lo)/2;
                    double d=order[mid].Value.Right-right;
                    if(upper ? d<=limit : d < -limit)lo=mid+1;
                    else hi=mid;
                }
                return lo;
            }
            internal void Query(Entry item,double limit) {
                int hits=0, rank=0;
                for(int k=Bound(item.Value.Right,limit,true);k>0;k-=k&-k) {
                    hits+=counts[k]; rank^=ranks[k];
                }
                for(int k=Bound(item.Value.Right,limit,false);k>0;k-=k&-k) {
                    hits-=counts[k]; rank^=ranks[k];
                }
                item.Hits=hits; item.Sole=hits==1 ? order[rank] : null;
            }
        }
        static void Sweep(List<Entry> from,List<Entry> to,double limit) {
            var edges=new ActiveEdges(to);
            int low=0, high=0;
            foreach(Entry e in from) {
                while(high<to.Count && to[high].Value.Left-e.Value.Left<=limit)
                    edges.Update(to[high++].Rank,1);
                while(low<high && e.Value.Left-to[low].Value.Left>limit)
                    edges.Update(to[low++].Rank,-1);
                edges.Query(e,limit);
            }
        }
        static void Classify(List<Entry> items,string[] statuses) {
            foreach(var item in items) {
                if(!item.Usable || item.Hits==0)continue;
                if(item.Hits>1 || item.Sole.Hits!=1 || item.Sole.Sole!=item)
                    statuses[item.Index]=Ambiguous;
                else if(!item.Sole.Usable)statuses[item.Index]=Blocked;
            }
        }
        static void Pass(List<Entry> plan,List<Entry> front,string[] p,string[] f,
            WindowPair[] pairs,double limit,bool precise,bool allowReview) {
            if(plan.Count==0 || front.Count==0)return;
            Sweep(plan,front,limit); Sweep(front,plan,limit);
            Classify(plan,p); Classify(front,f);
            foreach(Entry a in plan) {
                Entry b=a.Sole;
                if(b==null || b.Sole!=a || !a.Usable || !b.Usable)continue;
                if(a.Value.Right<=b.Value.Left || b.Value.Right<=a.Value.Left)continue;
                var pair=new WindowPair(a.Index,b.Index,a.Value,b.Value);
                bool exact=precise && !pair.DivisionChanged;
                if(!exact && !allowReview)continue;
                pairs[a.Index]=pair;
                p[a.Index]=f[b.Index]=exact ? Exact : Review;
            }
        }

        /// <summary>
        /// No automatic binding. A unique coincident shape is still only evidence.
        /// All exact boundary contenders, including ambiguous and hidden ones,
        /// are reserved before the looser pass. Set reviewMm to zero for exact only.
        /// </summary>
        public static WindowMatchResult Suggest(IList<WindowSpan> plan,IList<WindowSpan> front,
            double toleranceMm=0.01,double reviewMm=300) {
            if(plan==null)throw new ArgumentNullException("plan");
            if(front==null)throw new ArgumentNullException("front");
            if(!WindowSpan.Finite(toleranceMm) || toleranceMm<0)throw new ArgumentOutOfRangeException("toleranceMm");
            if(!WindowSpan.Finite(reviewMm) || reviewMm<0 || (reviewMm>0 && reviewMm<toleranceMm))
                throw new ArgumentOutOfRangeException("reviewMm");
            var groups=new Dictionary<string,Group>(StringComparer.Ordinal);
            string[] p=Collect(plan,true,groups), f=Collect(front,false,groups);
            var pairs=new WindowPair[p.Length];
            foreach(Group g in groups.Values) {
                if(g.Plan.Count==0 || g.Front.Count==0)continue;
                g.Plan.Sort((a,b)=>a.Value.Left.CompareTo(b.Value.Left));
                g.Front.Sort((a,b)=>a.Value.Left.CompareTo(b.Value.Left));
                Pass(g.Plan,g.Front,p,f,pairs,toleranceMm,true,reviewMm>0);
                if(reviewMm>toleranceMm)
                    Pass(g.Plan.FindAll(x=>x.Hits==0),g.Front.FindAll(x=>x.Hits==0),
                        p,f,pairs,reviewMm,false,true);
            }
            return new WindowMatchResult(p,f,pairs);
        }
    }
}
