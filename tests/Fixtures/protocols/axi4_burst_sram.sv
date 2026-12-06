`timescale 1ns/1ps
// Full AXI4 32-bit burst SRAM (64 words = 256 bytes) supporting FIXED, INCR, and WRAP bursts, byte strobes, IDs, and SLVERR.
module axi4_burst_sram(
    input  wire        clk,
    input  wire        reset_n,
    input  wire [3:0]  awid,
    input  wire [11:0] awaddr,
    input  wire [7:0]  awlen,
    input  wire [2:0]  awsize,
    input  wire [1:0]  awburst,
    input  wire        awvalid,
    output wire        awready,
    input  wire [31:0] wdata,
    input  wire [3:0]  wstrb,
    input  wire        wlast,
    input  wire        wvalid,
    output wire        wready,
    output reg  [3:0]  bid,
    output reg  [1:0]  bresp,
    output reg         bvalid,
    input  wire        bready,
    input  wire [3:0]  arid,
    input  wire [11:0] araddr,
    input  wire [7:0]  arlen,
    input  wire [2:0]  arsize,
    input  wire [1:0]  arburst,
    input  wire        arvalid,
    output wire        arready,
    output reg  [3:0]  rid,
    output reg  [31:0] rdata,
    output reg  [1:0]  rresp,
    output reg         rlast,
    output reg         rvalid,
    input  wire        rready
);
    reg [31:0] mem [0:63];
    integer i;

    // Write state machine: 0=AW_IDLE, 1=W_DATA
    reg        w_active;
    reg [3:0]  w_id;
    reg [11:0] w_addr;
    reg [7:0]  w_len;
    reg [2:0]  w_size;
    reg [1:0]  w_burst;
    reg        w_err;

    // Read state machine: 0=AR_IDLE, 1=R_DATA
    reg        r_active;
    reg [3:0]  r_id;
    reg [11:0] r_addr;
    reg [7:0]  r_len;
    reg [2:0]  r_size;
    reg [1:0]  r_burst;
    reg [7:0]  r_rem;

    assign awready = reset_n && !w_active && !bvalid;
    assign wready  = reset_n && w_active;
    assign arready = reset_n && !r_active && !rvalid;

    function automatic [11:0] step_addr(input [11:0] cur, input [7:0] len, input [2:0] sz, input [1:0] brst);
        reg [11:0] beat_bytes;
        reg [11:0] wrap_mask;
        begin
            beat_bytes = 12'd1 << sz;
            if (brst == 2'd0) step_addr = cur;
            else if (brst == 2'd1) step_addr = cur + beat_bytes;
            else begin
                wrap_mask = ({4'b0, len} << sz) | (beat_bytes - 12'd1);
                step_addr = (cur & ~wrap_mask) | ((cur + beat_bytes) & wrap_mask);
            end
        end
    endfunction

    wire [11:0] ar_next_addr = step_addr(araddr, arlen, arsize, arburst);
    wire [11:0] r_next_addr  = step_addr(r_addr, r_len, r_size, r_burst);
    wire [11:0] w_next_addr  = step_addr(w_addr, w_len, w_size, w_burst);

    always @(posedge clk) begin
        if (!reset_n) begin
            w_active <= 1'b0; w_id <= 4'd0; w_addr <= 12'd0; w_len <= 8'd0; w_size <= 3'd2; w_burst <= 2'd1; w_err <= 1'b0;
            bid <= 4'd0; bresp <= 2'd0; bvalid <= 1'b0;
            r_active <= 1'b0; r_id <= 4'd0; r_addr <= 12'd0; r_len <= 8'd0; r_size <= 3'd2; r_burst <= 2'd1; r_rem <= 8'd0;
            rid <= 4'd0; rdata <= 32'd0; rresp <= 2'd0; rlast <= 1'b0; rvalid <= 1'b0;
            for (i = 0; i < 64; i = i + 1) mem[i] <= 32'b0;
        end else begin
            // Write channel
            if (bvalid && bready) bvalid <= 1'b0;
            if (awvalid && awready) begin
                w_active <= 1'b1;
                w_id     <= awid;
                w_addr   <= awaddr;
                w_len    <= awlen;
                w_size   <= awsize;
                w_burst  <= awburst;
                w_err    <= 1'b0;
            end else if (wvalid && wready) begin
                if (w_addr < 12'd256) begin
                    for (i = 0; i < 4; i = i + 1)
                        if (wstrb[i]) mem[w_addr[7:2]][8*i +: 8] <= wdata[8*i +: 8];
                end else begin
                    w_err <= 1'b1;
                end
                w_addr <= w_next_addr;
                if (wlast) begin
                    w_active <= 1'b0;
                    bid      <= w_id;
                    bresp    <= (w_err || w_addr >= 12'd256) ? 2'd2 : 2'd0;
                    bvalid   <= 1'b1;
                end
            end

            // Read channel
            if (arvalid && arready) begin
                rid    <= arid;
                rdata  <= (araddr < 12'd256) ? mem[araddr[7:2]] : 32'd0;
                rresp  <= (araddr < 12'd256) ? 2'd0 : 2'd2;
                rlast  <= (arlen == 8'd0);
                rvalid <= 1'b1;
                if (arlen != 8'd0) begin
                    r_active <= 1'b1;
                    r_id     <= arid;
                    r_len    <= arlen;
                    r_size   <= arsize;
                    r_burst  <= arburst;
                    r_rem    <= arlen;
                    r_addr   <= ar_next_addr;
                end
            end else if (rvalid && rready) begin
                if (r_active) begin
                    rid    <= r_id;
                    rdata  <= (r_addr < 12'd256) ? mem[r_addr[7:2]] : 32'd0;
                    rresp  <= (r_addr < 12'd256) ? 2'd0 : 2'd2;
                    rlast  <= (r_rem == 8'd1);
                    rvalid <= 1'b1;
                    r_addr <= r_next_addr;
                    if (r_rem == 8'd1) r_active <= 1'b0;
                    else r_rem <= r_rem - 8'd1;
                end else begin
                    rvalid <= 1'b0;
                    rlast  <= 1'b0;
                end
            end
        end
    end
endmodule
